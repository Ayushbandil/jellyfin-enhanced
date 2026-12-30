using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Playlists;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Helpers;

/// <summary>
/// Collects the files below a set of items and writes them to a zip archive, keeping the folder structure.
/// </summary>
public class ZipDownloadHelper
{
    /// <summary>
    /// The name of the text entry that lists the files which could not be added to the archive.
    /// </summary>
    public const string SkippedListName = "_not included.txt";

    private const int CopyBufferSize = 1024 * 1024;

    private static readonly HashSet<char> _invalidNameChars = ['<', '>', ':', '"', '/', '\\', '|', '?', '*'];

    private static readonly HashSet<string> _photoAndVideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".tif", ".tiff", ".heic", ".heif", ".avif", ".jxl",
        ".dng", ".cr2", ".cr3", ".crw", ".nef", ".arw", ".orf", ".rw2", ".raf", ".pef", ".srw",
        ".mp4", ".mov", ".m4v", ".avi", ".mkv", ".mts", ".m2ts", ".3gp", ".wmv", ".mpg", ".mpeg", ".webm"
    };

    private static readonly HashSet<string> _systemFiles = new(StringComparer.OrdinalIgnoreCase) { "Thumbs.db", "desktop.ini" };

    private readonly ILogger _logger;
    private readonly MediaType? _mediaType;
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _visitedItems = [];
    private readonly List<(string EntryName, string FilePath)> _files = [];
    private readonly Dictionary<(string ParentFolder, string Path), string> _subfolders = [];
    private readonly HashSet<string> _listedDirectories = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _skipped = [];
    private readonly List<string> _otherFiles = [];
    private int _otherFileCount;

    /// <summary>
    /// Initializes a new instance of the <see cref="ZipDownloadHelper"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    /// <param name="mediaType">Only includes files of this type, if set.</param>
    public ZipDownloadHelper(ILogger logger, MediaType? mediaType = null)
    {
        _logger = logger;
        _mediaType = mediaType;
        _usedNames.Add(SkippedListName);
    }

    /// <summary>
    /// Gets the files that will be added to the archive.
    /// </summary>
    public IReadOnlyList<(string EntryName, string FilePath)> Files => _files;

    /// <summary>
    /// Gets the number of items that can't be downloaded and of files that Jellyfin doesn't know.
    /// </summary>
    public int SkippedCount => _skipped.Count + _otherFileCount;

    /// <summary>
    /// Makes a file or folder name safe to extract on any operating system.
    /// </summary>
    /// <param name="name">The name.</param>
    /// <returns>The safe name.</returns>
    public static string GetSafeName(string? name)
    {
        var builder = new StringBuilder(name?.Length ?? 0);
        foreach (var c in name ?? string.Empty)
        {
            builder.Append(char.IsControl(c) || _invalidNameChars.Contains(c) ? '_' : c);
        }

        // Windows drops trailing dots and spaces. This also takes care of "." and "..".
        var result = builder.ToString().Trim().TrimEnd('.', ' ');
        return result.Length == 0 ? "_" : result;
    }

    /// <summary>
    /// Adds an item. Folders are added with everything below them that the user can see and download.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="user">The user.</param>
    public void AddItem(BaseItem item, User user)
        => AddItem(item, user, string.Empty, []);

    /// <summary>
    /// Adds a file.
    /// </summary>
    /// <param name="folder">The folder in the archive. Empty, or ending with a slash.</param>
    /// <param name="filePath">The path of the file on disk.</param>
    public void AddFile(string folder, string filePath)
        => _files.Add((GetUniqueName(folder, GetSafeName(Path.GetFileName(filePath))), filePath));

    /// <summary>
    /// Adds the photos and videos of a folder on disk that are not in the library, such as photos that are named like a video
    /// and are used as its image. Other files are only counted.
    /// </summary>
    /// <param name="folder">The folder in the archive. Empty, or ending with a slash.</param>
    /// <param name="directory">The path of the folder on disk.</param>
    /// <param name="knownPaths">The paths that have already been added.</param>
    /// <param name="getHiddenPaths">Gets the paths of the items in the folder that the user is not allowed to see.</param>
    public void AddUnknownFiles(string folder, string directory, IReadOnlySet<string> knownPaths, Func<IReadOnlyCollection<string>> getHiddenPaths)
    {
        // The drive can be disconnected, and a library can have a folder and another folder inside of it
        if (!Directory.Exists(directory) || !_listedDirectories.Add(Path.TrimEndingDirectorySeparator(directory)))
        {
            return;
        }

        List<FileInfo> files;
        try
        {
            // Skips hidden and system files
            files = new DirectoryInfo(directory).EnumerateFiles("*", new EnumerationOptions())
                .Where(f => !knownPaths.Contains(f.FullName) && !f.Name.StartsWith('.') && !_systemFiles.Contains(f.Name))
                .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to list {Path} for the zip download", directory);
            return;
        }

        if (files.Count == 0)
        {
            return;
        }

        // The image of a hidden video has to stay hidden as well
        var hiddenNames = getHiddenPaths().Select(p => Path.GetFileNameWithoutExtension(p)).ToList();
        var otherCount = 0;
        foreach (var file in files)
        {
            if (hiddenNames.Exists(n => file.Name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (_photoAndVideoExtensions.Contains(file.Extension))
            {
                AddFile(folder, ResolvePath(file.FullName));
            }
            else
            {
                otherCount++;
            }
        }

        if (otherCount > 0)
        {
            _otherFileCount += otherCount;
            _otherFiles.Add(string.Format(CultureInfo.InvariantCulture, "{0} ({1})", folder, otherCount));
        }
    }

    /// <summary>
    /// Gets the folder in the archive for a file, keeping the folders between the folder that is downloaded and the file.
    /// Jellyfin shows a movie without the folder that it is in, for example.
    /// </summary>
    /// <param name="parentFolder">The folder in the archive. Empty, or ending with a slash.</param>
    /// <param name="parentPaths">The paths on disk of that folder.</param>
    /// <param name="path">The path of the file or folder on disk.</param>
    /// <returns>The parent folder, or the folder below it that the file belongs in.</returns>
    public string GetSubfolder(string parentFolder, IReadOnlyList<string> parentPaths, string? path)
    {
        var directory = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(directory))
        {
            return parentFolder;
        }

        foreach (var parentPath in parentPaths)
        {
            var relative = Path.GetRelativePath(parentPath, directory);
            if (relative == ".")
            {
                return parentFolder;
            }

            if (Path.IsPathRooted(relative) || relative.Split(Path.DirectorySeparatorChar)[0] == "..")
            {
                continue;
            }

            var result = parentFolder;
            var current = parentPath;
            foreach (var name in relative.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, name);
                if (!_subfolders.TryGetValue((result, current), out var subfolder))
                {
                    subfolder = GetUniqueName(result, GetSafeName(name)) + "/";
                    _subfolders[(result, current)] = subfolder;
                }

                result = subfolder;
            }

            return result;
        }

        return parentFolder;
    }

    /// <summary>
    /// Counts the files that are on disk right now. Items stay in the library while their drive is disconnected.
    /// </summary>
    /// <returns>The number of files, their total size in bytes and the number of missing files.</returns>
    public (int FileCount, long TotalSize, int MissingCount) GetAvailableFiles()
    {
        var count = 0;
        long totalSize = 0;
        foreach (var (_, filePath) in _files)
        {
            var info = new FileInfo(filePath);
            if (info.Exists)
            {
                count++;
                totalSize += info.Length;
            }
        }

        return (count, totalSize, _files.Count - count);
    }

    /// <summary>
    /// Writes the archive.
    /// </summary>
    /// <param name="output">The stream to write to. It does not have to be seekable.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public async Task WriteAsync(Stream output, CancellationToken cancellationToken)
    {
        var skipped = new List<string>(_skipped);
        var archive = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, true, null, cancellationToken).ConfigureAwait(false);
        await using (archive.ConfigureAwait(false))
        {
            foreach (var (entryName, filePath) in _files)
            {
                FileStream source;
                DateTime lastWrite;
                try
                {
                    source = new FileStream(
                        filePath,
                        FileMode.Open,
                        FileAccess.Read,
                        FileShare.ReadWrite | FileShare.Delete,
                        1,
                        FileOptions.Asynchronous | FileOptions.SequentialScan);
                    lastWrite = File.GetLastWriteTime(filePath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning(ex, "Unable to open {Path}, leaving it out of the zip download", filePath);
                    skipped.Add(entryName);
                    continue;
                }

                await using (source.ConfigureAwait(false))
                {
                    // Media is already compressed, so storing it saves a lot of CPU time.
                    var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
                    if (lastWrite.Year is >= 1980 and <= 2107)
                    {
                        entry.LastWriteTime = lastWrite;
                    }

                    var destination = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                    await using (destination.ConfigureAwait(false))
                    {
                        await source.CopyToAsync(destination, CopyBufferSize, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (skipped.Count > 0 || _otherFiles.Count > 0)
            {
                var entry = archive.CreateEntry(SkippedListName);
                var destination = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (destination.ConfigureAwait(false))
                {
                    var text = new StringBuilder();
                    AppendList(text, "These items could not be downloaded:", skipped);
                    AppendList(text, "These folders have other files that are not photos or videos (number of files):", _otherFiles);
                    await destination.WriteAsync(Encoding.UTF8.GetBytes(text.ToString()), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private static void AppendList(StringBuilder text, string title, List<string> lines)
    {
        if (lines.Count > 0)
        {
            text.Append(title).Append("\r\n").AppendJoin("\r\n", lines).Append("\r\n\r\n");
        }
    }

    private void AddItem(BaseItem item, User user, string parentFolder, string[] parentPaths)
    {
        // An item can be selected together with its folder, and collections can contain each other.
        if (!_visitedItems.Add(item.Id))
        {
            return;
        }

        parentFolder = GetSubfolder(parentFolder, parentPaths, item.Path);

        if (item is Folder folder)
        {
            // Collections and playlists are folders in the Jellyfin data directory, their name is what the user knows.
            var name = item is BoxSet or Playlist || string.IsNullOrEmpty(item.Path)
                ? item.Name
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path));
            var entryFolder = GetUniqueName(parentFolder, GetSafeName(name)) + "/";

            // The path of a library is its folder in the Jellyfin data directory
            var paths = item switch
            {
                BoxSet or Playlist => [],
                CollectionFolder => folder.PhysicalLocations.Where(p => !string.Equals(p, item.Path, StringComparison.OrdinalIgnoreCase)).ToArray(),
                _ => folder.PhysicalLocations
            };
            var children = folder.GetChildren(user, true);
            foreach (var child in children.OrderBy(i => i.SortName, StringComparer.OrdinalIgnoreCase))
            {
                AddItem(child, user, entryFolder, paths);
            }

            // With a type, only the files that the page shows are wanted
            if (_mediaType is null
                && paths.Length > 0
                && BaseItem.LibraryManager.GetContentType(folder) is CollectionType.homevideos or CollectionType.photos
                && BaseItem.LibraryManager.GetLibraryOptions(folder).EnablePhotos)
            {
                var knownPaths = children.Select(i => i.Path).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var path in paths.Concat(paths.SelectMany(GetUploadFolders)))
                {
                    AddUnknownFiles(
                        entryFolder,
                        path,
                        knownPaths,
                        () => folder.Children.Select(i => i.Path).OfType<string>().Where(p => !knownPaths.Contains(p)).ToList());
                }
            }

            return;
        }

        if (_mediaType is not null && item.MediaType != _mediaType)
        {
            return;
        }

        if (item.CanDownload(user))
        {
            // The list of items in a folder can still have a deleted file. If the folder is missing too, the drive is disconnected.
            if (!File.Exists(item.Path) && Directory.Exists(Path.GetDirectoryName(item.Path)))
            {
                return;
            }

            AddFile(parentFolder, ResolvePath(item.Path));

            if (item is Video video)
            {
                foreach (var part in video.GetAdditionalParts(user))
                {
                    AddItem(part, user, parentFolder, []);
                }
            }
        }
        else if (!item.IsVirtualItem)
        {
            _skipped.Add(parentFolder + GetSafeName(item.Name));
        }
    }

    private static IReadOnlyList<string> GetUploadFolders(string path)
    {
        try
        {
            return UploadOverlay.GetMirrors(path);
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static string ResolvePath(string path)
    {
        var resolved = FileSystemHelper.ResolveLinkTarget(path, returnFinalTarget: true);
        return resolved is not null && resolved.Exists ? resolved.FullName : path;
    }

    private string GetUniqueName(string folder, string name)
    {
        var candidate = folder + name;
        for (var i = 2; !_usedNames.Add(candidate); i++)
        {
            candidate = string.Format(
                CultureInfo.InvariantCulture,
                "{0}{1} ({2}){3}",
                folder,
                Path.GetFileNameWithoutExtension(name),
                i,
                Path.GetExtension(name));
        }

        return candidate;
    }
}
