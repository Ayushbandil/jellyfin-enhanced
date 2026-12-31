using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Persistence;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Library
{
    /// <summary>
    /// Follows files that were moved.
    /// </summary>
    public partial class LibraryManager
    {
        /// <inheritdoc />
        public async Task<IReadOnlyDictionary<Guid, Guid>> FollowMovesAsync(IReadOnlyList<MovedPath> moved)
        {
            var moves = new List<ItemMove>();
            var folders = new List<(string Old, string New)>();
            var names = new Dictionary<Guid, string>();
            var parents = new HashSet<Folder>();
            foreach (var root in moved)
            {
                var (oldPath, newPath) = root.Paths[0];

                // The objects are not the ones that others use, so they can be changed to find out the new values
                var items = _persistenceService.GetIdsByPath(oldPath, root.IsFolder)
                    .Select(id => _itemRepository.RetrieveItem(id))
                    .Where(i => i is not null && i.SourceType == SourceType.Library)
                    .ToList();
                if (items.Count == 0 || items[0].Path != oldPath)
                {
                    continue;
                }

                parents.Add(root.NewParent);
                if (items[0].GetParent() is Folder oldParent)
                {
                    parents.Add(oldParent);
                }

                foreach (var item in items)
                {
                    var (oldId, path, oldKeys, oldFolders) = (item.Id, item.Path, item.GetUserDataKeys(), GetDataFolders(item));
                    item.Path = newPath + path[oldPath.Length..];
                    item.Id = GetNewItemId(item.Path, item.GetType());
                    moves.Add(new(oldId, item.Id, item.Path, path == oldPath ? root.NewParent.Id : null, oldKeys.Zip(item.GetUserDataKeys(), KeyValuePair.Create).ToArray(), root.Paths));
                    folders.AddRange(oldFolders.Zip(GetDataFolders(item)).Where(f => f.First != f.Second));
                    if (path == oldPath && item.Name == Path.GetFileName(oldPath))
                    {
                        names[item.Id] = Path.GetFileName(newPath);
                    }
                    else if (path == oldPath && item.Name == Path.GetFileNameWithoutExtension(oldPath))
                    {
                        names[item.Id] = Path.GetFileNameWithoutExtension(newPath);
                    }
                }
            }

            if (moves.Count == 0)
            {
                return new Dictionary<Guid, Guid>();
            }

            // A scan can have found the file at its new place already
            var known = moves.Where(m => !m.NewId.Equals(m.OldId)).Select(m => m.NewId).Where(id => _itemRepository.RetrieveItem(id) is not null).ToArray();
            if (known.Length > 0)
            {
                _persistenceService.DeleteItem(known);
            }

            var playlists = _persistenceService.MoveItems(moves);
            var ids = moves.ToDictionary(m => m.OldId, m => m.NewId);

            // Nobody may go on with the old objects
            foreach (var id in ids.Keys.Concat(ids.Values))
            {
                _cache.TryRemove(id, out _);
            }

            _userDataManager.Forget(_userManager.GetUsers(), ids.Keys.Concat(ids.Values).ToHashSet());
            foreach (var parent in parents.Concat(parents.Select(p => GetItemById(p.Id)).OfType<Folder>()))
            {
                parent.Children = null;
                parent.UserData = null;
            }

            foreach (var (oldFolder, newFolder) in folders)
            {
                try
                {
                    if (Directory.Exists(oldFolder))
                    {
                        if (Directory.Exists(newFolder))
                        {
                            Directory.Delete(newFolder, true);
                        }

                        Directory.CreateDirectory(Path.GetDirectoryName(newFolder)!);
                        Directory.Move(oldFolder, newFolder);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Jellyfin makes thumbnails again when they are missing
                    _logger.LogWarning(ex, "Unable to move {Path}", oldFolder);
                }
            }

            // Saving the items again updates what depends on the folders above them
            foreach (var part in moves.Chunk(200))
            {
                var items = part.Select(m => GetItemById(m.NewId)).Where(i => i is not null).Select(i => i!).ToArray();
                foreach (var item in items)
                {
                    if (names.TryGetValue(item.Id, out var name))
                    {
                        item.Name = name;
                        item.ForcedSortName = null;
                        item.SortName = null;
                    }
                }

                _persistenceService.SaveItems(items, CancellationToken.None);
            }

            foreach (var playlistId in playlists)
            {
                if (GetItemById(playlistId) is Folder playlist)
                {
                    foreach (var child in playlist.LinkedChildren)
                    {
                        if (child.ItemId.HasValue && ids.TryGetValue(child.ItemId.Value, out var newId))
                        {
                            child.ItemId = newId;
                        }
                    }

                    await RunMetadataSavers(playlist, ItemUpdateType.MetadataEdit).ConfigureAwait(false);
                }
            }

            _logger.LogInformation("Followed {Count} items that were moved", moves.Count);
            return ids;
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<Guid, Guid> ConvertToAlbum(Folder folder)
        {
            if (folder.GetType() != typeof(Folder) || folder.GetParent() is not Folder parent
                || ResolvePath(_fileSystem.GetDirectoryInfo(folder.Path), parent, null, GetContentType(parent)) is not PhotoAlbum)
            {
                return new Dictionary<Guid, Guid>();
            }

            var newId = GetNewItemId(folder.Path, typeof(PhotoAlbum));
            if (_itemRepository.RetrieveItem(newId) is not null)
            {
                _persistenceService.DeleteItem([newId]);
            }

            _persistenceService.MoveItems([new(folder.Id, newId, folder.Path, null, [], [], typeof(PhotoAlbum).FullName)]);
            var children = _persistenceService.GetIdsByPath(folder.Path, true);
            foreach (var id in children.Append(folder.Id))
            {
                _cache.TryRemove(id, out _);
            }

            _userDataManager.Forget(_userManager.GetUsers(), [folder.Id, newId]);
            parent.Children = null;
            if (GetItemById(parent.Id) is Folder known)
            {
                known.Children = null;
            }

            return new Dictionary<Guid, Guid> { [folder.Id] = newId };
        }

        // Always the same folders in the same order for the same type of item
        private List<string> GetDataFolders(BaseItem item)
        {
            var id = item.Id.ToString("N");
            return
            [
                item.GetInternalMetadataPath(),
                _pathManager.GetTrickplayDirectory(item, false),
                _pathManager.GetAttachmentFolderPath(id)!,
                _pathManager.GetSubtitleFolderPath(id)!
            ];
        }
    }
}
