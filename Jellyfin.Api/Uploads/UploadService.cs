using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Configuration;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaEncoding;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Uploads;

/// <summary>
/// Receives files in pieces, checks them, and puts them in the uploads folder. It never writes to a library folder.
/// </summary>
public sealed class UploadService : IDisposable
{
    /// <summary>How much a browser sends at once. Cloudflare refuses requests over 100 MB, Jellyfin over 28.6 MB.</summary>
    public const int ChunkBytes = 16 * 1024 * 1024;

    private const long Gigabyte = 1024L * 1024 * 1024;
    private const int MaxUnfinished = 100;
    private const int MaxPathLength = 240;
    private static readonly TimeSpan _maxAge = TimeSpan.FromDays(7);

    private readonly ILogger<UploadService> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IServerConfigurationManager _config;
    private readonly IMediaEncoder _mediaEncoder;
    private readonly IActivityManager _activityManager;
    private readonly IFileSystem _fileSystem;
    private readonly ConcurrentDictionary<Guid, byte> _busy = new();
    private readonly ConcurrentDictionary<string, bool> _requested = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<Guid, string> _folderPaths = new();
    private readonly SemaphoreSlim _namesLock = new(1, 1);
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private readonly SemaphoreSlim _checkLock = new(2, 2);

    /// <summary>Initializes a new instance of the <see cref="UploadService"/> class.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="config">The configuration.</param>
    /// <param name="mediaEncoder">The media encoder.</param>
    /// <param name="activityManager">The activity manager.</param>
    /// <param name="fileSystem">The file system.</param>
    public UploadService(
        ILogger<UploadService> logger,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IServerConfigurationManager config,
        IMediaEncoder mediaEncoder,
        IActivityManager activityManager,
        IFileSystem fileSystem)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _config = config;
        _mediaEncoder = mediaEncoder;
        _activityManager = activityManager;
        _fileSystem = fileSystem;
    }

    private long MaxFileBytes => _config.Configuration.UploadMaxFileGigabytes * Gigabyte;

    /// <summary>Gets what a user can upload into a folder.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="folderId">The library folder.</param>
    /// <returns>The information.</returns>
    public UploadFolderDto GetFolderInfo(Guid userId, Guid folderId)
    {
        try
        {
            var (user, _) = GetTarget(userId, folderId);
            return new(true, GetUsedBytes(userId), GetLimit(user), MaxFileBytes, ChunkBytes, UploadFileChecker.Extensions);
        }
        catch (UploadException)
        {
            return new(false, 0, 0, 0, ChunkBytes, []);
        }
    }

    /// <summary>Starts an upload, or continues an unfinished one of the same file.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The file.</param>
    /// <returns>The state of the upload.</returns>
    public async Task<UploadStateDto> StartAsync(Guid userId, StartUploadDto request)
    {
        var (user, folder) = GetTarget(userId, request.FolderId);
        CheckName(request.Name);
        if (request.Size <= 0)
        {
            throw new UploadException(StatusCodes.Status400BadRequest, "Empty", "The file is empty");
        }

        if (request.Size > MaxFileBytes)
        {
            throw new UploadException(StatusCodes.Status413PayloadTooLarge, "TooLarge", Text("The file is larger than {0} GB", _config.Configuration.UploadMaxFileGigabytes));
        }

        var (libraryFolder, uploadFolder, name) = GetPaths(user, folder, request.Name);
        if (OperatingSystem.IsWindows() && Math.Max(libraryFolder.Length, uploadFolder.Length) + name.Length > MaxPathLength)
        {
            throw new UploadException(StatusCodes.Status400BadRequest, "BadName", "The name with its folders is too long for Windows");
        }

        await _namesLock.WaitAsync().ConfigureAwait(false);
        try
        {
            var unfinished = GetUnfinished();
            var known = unfinished.FirstOrDefault(u => u == new PendingUpload(u.Id, userId, request.FolderId, request.Name, request.Size, request.LastModified));
            if (known is not null)
            {
                return new(known.Id, GetOffset(known.Id), known.Size);
            }

            foreach (var directory in UploadOverlay.GetMirrors(libraryFolder).Append(libraryFolder))
            {
                if (UploadOverlay.HasSameFile(directory, name, request.Size, request.LastModified))
                {
                    throw new UploadException(StatusCodes.Status409Conflict, "Duplicate", "Already in this folder");
                }
            }

            if (unfinished.Count(u => u.UserId.Equals(userId)) >= MaxUnfinished)
            {
                throw new UploadException(StatusCodes.Status429TooManyRequests, "TooMany", "Too many unfinished uploads. Finish or cancel some first");
            }

            var limit = GetLimit(user);
            if (GetUsedBytes(userId) + request.Size > limit)
            {
                throw new UploadException(StatusCodes.Status413PayloadTooLarge, "OverLimit", Text("This would go over your limit of {0} GB for uploads that are not in the library yet", limit / Gigabyte));
            }

            CheckFreeSpace(unfinished.Sum(u => Math.Max(0, u.Size - GetOffset(u.Id))) + request.Size);

            var upload = new PendingUpload(Guid.NewGuid(), userId, request.FolderId, request.Name, request.Size, request.LastModified);
            Directory.CreateDirectory(UploadOverlay.StagingPath);
            await File.WriteAllTextAsync(GetInfoPath(upload.Id), JsonSerializer.Serialize(upload)).ConfigureAwait(false);
            await File.WriteAllBytesAsync(GetDataPath(upload.Id), []).ConfigureAwait(false);
            return new(upload.Id, 0, upload.Size);
        }
        finally
        {
            _namesLock.Release();
        }
    }

    /// <summary>Gets how much of an upload has arrived.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The upload.</param>
    /// <returns>The state of the upload.</returns>
    public UploadStateDto GetState(Guid userId, Guid id)
    {
        var upload = GetUpload(userId, id);
        return new(id, GetOffset(id), upload.Size);
    }

    /// <summary>Adds a piece to an upload. The last piece finishes it.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The upload.</param>
    /// <param name="offset">Where the piece starts.</param>
    /// <param name="content">The piece.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>The state of the upload.</returns>
    public async Task<UploadStateDto> AppendAsync(Guid userId, Guid id, long offset, Stream content, CancellationToken cancellationToken)
    {
        var upload = GetUpload(userId, id);
        if (!_busy.TryAdd(id, 0))
        {
            throw new UploadException(StatusCodes.Status423Locked, "Busy", "This upload is still receiving data");
        }

        try
        {
            // The permission or the library access can be taken away in the meantime
            var (user, folder) = GetTarget(userId, upload.FolderId);
            CheckFreeSpace(0);
            long arrived;
            var data = new FileStream(GetDataPath(id), FileMode.Open, FileAccess.Write, FileShare.Read);
            await using (data.ConfigureAwait(false))
            {
                if (data.Length != offset)
                {
                    throw new UploadException(StatusCodes.Status409Conflict, "Offset", data.Length.ToString(CultureInfo.InvariantCulture));
                }

                data.Seek(0, SeekOrigin.End);
                var buffer = new byte[128 * 1024];
                try
                {
                    int read;
                    while ((read = await content.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                    {
                        if (data.Position + read > upload.Size)
                        {
                            // The piece can't be right, so forget all of it
                            data.SetLength(offset);
                            throw new UploadException(StatusCodes.Status400BadRequest, "TooMuch", "More data arrived than announced");
                        }

                        await data.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    // What has arrived counts, also when the connection drops
                    await data.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                    RandomAccess.FlushToDisk(data.SafeFileHandle);
                }

                arrived = data.Length;
            }

            return arrived < upload.Size
                ? new(id, arrived, upload.Size)
                : new(id, arrived, upload.Size, await FinishAsync(user, folder, upload).ConfigureAwait(false));
        }
        finally
        {
            _busy.TryRemove(id, out _);
        }
    }

    /// <summary>Cancels an unfinished upload.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The upload.</param>
    public void Cancel(Guid userId, Guid id)
    {
        GetUpload(userId, id);
        if (!_busy.TryAdd(id, 0))
        {
            throw new UploadException(StatusCodes.Status423Locked, "Busy", "This upload is still receiving data");
        }

        try
        {
            Remove(id);
        }
        finally
        {
            _busy.TryRemove(id, out _);
        }
    }

    /// <summary>Lists finished uploads in the library right away.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="folderId">The library folder.</param>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public async Task ShowAsync(Guid userId, Guid folderId)
    {
        var (_, folder) = GetTarget(userId, folderId);

        // One request can cover many
        if (!_requested.TryAdd(folder.Path, true))
        {
            return;
        }

        await _refreshLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _requested.TryRemove(folder.Path, out _);
            await folder.ValidateChildren(new Progress<double>(), new MetadataRefreshOptions(new DirectoryService(_fileSystem)), true, false, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>Gets the uploads that wait to be moved into the library.</summary>
    /// <param name="userId">The user. Administrators get the uploads of everyone, for the libraries they can open.</param>
    /// <returns>The uploads.</returns>
    public WaitingUploadsDto GetWaiting(Guid userId)
    {
        var user = userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
        var isAdministrator = user?.HasPermission(PermissionKind.IsAdministrator) == true;
        var isOrganizer = user?.HasPermission(PermissionKind.EnableFileOrganizing) == true;
        var seesAll = isAdministrator || isOrganizer;
        if (user is null || (!seesAll && !user.HasPermission(PermissionKind.EnableContentUploading)))
        {
            throw new UploadException(StatusCodes.Status403Forbidden, "NotAllowed", "You are not allowed to upload");
        }

        try
        {
            var own = UploadOverlay.GetUserFolder(userId);
            if (UploadOverlay.Base is null || (!seesAll && (own is null || !Directory.Exists(own))))
            {
                return new([], 0);
            }

            var items = _libraryManager.GetItemList(new InternalItemsQuery(user) { IsUnsynced = true, Recursive = true, DtoOptions = new DtoOptions(true) })
                .DistinctBy(i => i.Path, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(i => i.Path, StringComparer.OrdinalIgnoreCase);
            var libraries = _libraryManager.GetUserRootFolder().GetChildren(user, true).OfType<Folder>().ToList();
            var otherFiles = 0;
            var folders = new List<WaitingFolderDto>();
            foreach (var group in UploadOverlay.GetWaitingFiles(seesAll ? null : own).GroupBy(f => UploadOverlay.ToLibraryPath(f.DirectoryName!), StringComparer.OrdinalIgnoreCase))
            {
                var files = group.OrderByDescending(f => f.CreationTimeUtc).ToArray();

                // Jellyfin doesn't list a new folder before the next scan
                var folder = _libraryManager.FindByPath(group.Key, true);
                var library = GetLibraryName(user, group.Key);
                if (files.All(f => !items.ContainsKey(f.FullName)) && folder?.IsVisibleStandalone(user) != true && (folder is not null || library is null))
                {
                    otherFiles += files.Length;
                    continue;
                }

                folders.Add(new(
                    folder?.Id,
                    Path.GetFileName(group.Key),
                    library,
                    isAdministrator ? group.Key : null,
                    !Directory.Exists(group.Key),
                    isOrganizer && FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, group.Key, libraries),
                    isAdministrator ? files.Select(f => f.DirectoryName!).Distinct().Order(StringComparer.Ordinal).Select(d => new WaitingSourceDto(UploadOverlay.GetUploader(d)!, d)).ToArray() : [],
                    files.Select(f =>
                    {
                        var item = items.GetValueOrDefault(f.FullName);
                        return new WaitingFileDto(Files.FileService.GetUploadKey(f.FullName), item?.Id, f.Name, UploadOverlay.GetUploader(f.FullName)!, f.Length, f.CreationTimeUtc, item?.GetBaseItemKind().ToString(), item?.MediaType.ToString(), item?.HasImage(ImageType.Primary) == true);
                    }).ToArray()));
            }

            return new(folders.OrderByDescending(f => f.Files[0].Uploaded).ToArray(), isAdministrator ? otherFiles : 0);
        }
        catch (Exception ex) when (ex is UploadsUnavailableException or IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(ex, "Unable to list the waiting uploads");
            throw new UploadException(StatusCodes.Status503ServiceUnavailable, "Unavailable", "The uploads folder is not available");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _namesLock.Dispose();
        _refreshLock.Dispose();
        _checkLock.Dispose();
    }

    private static string Text(string format, object value) => string.Format(CultureInfo.InvariantCulture, format, value);

    private static string GetInfoPath(Guid id) => Path.Combine(UploadOverlay.StagingPath, id.ToString("N") + ".json");

    private static string GetDataPath(Guid id) => Path.Combine(UploadOverlay.StagingPath, id.ToString("N") + ".part");

    private static long GetOffset(Guid id)
    {
        var file = new FileInfo(GetDataPath(id));
        return file.Exists ? file.Length : 0;
    }

    private static long GetLimit(User user)
        => user.GetPreferenceValues<int>(PreferenceKind.UploadLimitGigabytes).DefaultIfEmpty(50).First() * Gigabyte;

    private static void CheckName(string name)
    {
        var parts = name.Split('/');
        if (parts.Length > 20 || parts.Any(IsBadName))
        {
            throw new UploadException(StatusCodes.Status400BadRequest, "BadName", "Windows can't store this file or folder name");
        }

        if (!UploadFileChecker.IsAcceptedName(parts[^1]))
        {
            throw new UploadException(StatusCodes.Status415UnsupportedMediaType, "Type", "Only photos and videos can be uploaded: " + string.Join(", ", UploadFileChecker.Extensions.Select(e => e[1..].ToUpperInvariant())));
        }
    }

    private static bool IsBadName(string part)
        => string.IsNullOrWhiteSpace(part) || part.Length > 200
            || part[0] is '.' or ' ' || part[^1] is '.' or ' '
            || part.Any(c => char.IsControl(c) || "\\:*?\"<>|".Contains(c, StringComparison.Ordinal))
            || UploadOverlay.IsReservedName(part);

    private static void Remove(Guid id)
    {
        File.Delete(GetDataPath(id));
        File.Delete(GetInfoPath(id));
    }

    // All unfinished uploads. Those that nobody continued for a week are removed.
    private List<PendingUpload> GetUnfinished()
    {
        var result = new List<PendingUpload>();
        if (!Directory.Exists(UploadOverlay.StagingPath))
        {
            return result;
        }

        foreach (var path in Directory.EnumerateFiles(UploadOverlay.StagingPath, "*.json"))
        {
            try
            {
                var upload = JsonSerializer.Deserialize<PendingUpload>(File.ReadAllText(path))!;
                var lastChange = File.Exists(GetDataPath(upload.Id)) ? File.GetLastWriteTimeUtc(GetDataPath(upload.Id)) : File.GetLastWriteTimeUtc(path);
                if (DateTime.UtcNow - lastChange > _maxAge && !_busy.ContainsKey(upload.Id))
                {
                    _logger.LogInformation("Removing the unfinished upload {Name}", upload.Name);
                    Remove(upload.Id);
                }
                else
                {
                    result.Add(upload);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                _logger.LogWarning(ex, "Unable to read {Path}", path);
            }
        }

        return result;
    }

    private PendingUpload GetUpload(Guid userId, Guid id)
    {
        if (!UploadOverlay.IsAvailable)
        {
            throw new UploadException(StatusCodes.Status503ServiceUnavailable, "Unavailable", "The uploads folder is not available");
        }

        var path = GetInfoPath(id);
        var upload = File.Exists(path) ? JsonSerializer.Deserialize<PendingUpload>(File.ReadAllText(path)) : null;
        return upload is not null && upload.UserId.Equals(userId)
            ? upload
            : throw new UploadException(StatusCodes.Status404NotFound, "Unknown", "This upload doesn't exist anymore");
    }

    private long GetUsedBytes(Guid userId)
    {
        var folder = UploadOverlay.GetUserFolder(userId);
        var waiting = folder is null || !Directory.Exists(folder) ? 0 : new DirectoryInfo(folder).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
        return waiting + GetUnfinished().Where(u => u.UserId.Equals(userId)).Sum(u => u.Size);
    }

    private void CheckFreeSpace(long needed)
    {
        var free = new DriveInfo(OperatingSystem.IsWindows() ? Path.GetPathRoot(UploadOverlay.Base!)! : UploadOverlay.Base!).AvailableFreeSpace;
        if (free - needed < _config.Configuration.UploadMinFreeSpaceGigabytes * Gigabyte)
        {
            throw new UploadException(StatusCodes.Status507InsufficientStorage, "DiskFull", "The server is running out of space for uploads");
        }
    }

    // The standard permission check always lets administrators and API keys pass, uploads don't
    private (User User, Folder Folder) GetTarget(Guid userId, Guid folderId)
    {
        var user = userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId);
        if (user is null || !user.HasPermission(PermissionKind.EnableContentUploading))
        {
            throw new UploadException(StatusCodes.Status403Forbidden, "NotAllowed", "You are not allowed to upload");
        }

        if (!UploadOverlay.IsAvailable)
        {
            throw new UploadException(StatusCodes.Status503ServiceUnavailable, "Unavailable", "The uploads folder is not available");
        }

        var item = _libraryManager.GetItemById<BaseItem>(folderId, user);
        if (item is null && _folderPaths.TryGetValue(folderId, out var knownPath) && _libraryManager.FindByPath(knownPath, true) is { } renewed)
        {
            // A folder gets another ID when its first photo makes it an album. Uploads that are under way go on.
            item = _libraryManager.GetItemById<BaseItem>(renewed.Id, user);
        }

        var libraries = item is null ? [] : _libraryManager.GetCollectionFolders(item).OfType<CollectionFolder>().ToArray();
        if (item is UserView view)
        {
            item = _libraryManager.GetItemById<BaseItem>(view.DisplayParentId, user);
        }

        if (item is CollectionFolder collection)
        {
            // A library can have several folders. Take the first one that is there.
            libraries = [collection];
            item = collection.GetPhysicalFolders().FirstOrDefault(f => Directory.Exists(f.Path));
        }

        if (item is not Folder folder || (item.GetType() != typeof(Folder) && item.GetType() != typeof(PhotoAlbum)) || string.IsNullOrEmpty(folder.Path)
            || !libraries.Any(l => l.CollectionType is CollectionType.homevideos or CollectionType.photos))
        {
            throw new UploadException(StatusCodes.Status404NotFound, "NoFolder", "Uploads only go into folders of photo and home video libraries");
        }

        var locations = GetLibraryLocations();
        if (locations.Any(l => UploadOverlay.IsSameOrUnder(l, UploadOverlay.Base!) || UploadOverlay.IsSameOrUnder(UploadOverlay.Base!, l)))
        {
            _logger.LogError("Uploads are off, because the uploads folder {Path} is in a library or has one in it", UploadOverlay.Base);
            throw new UploadException(StatusCodes.Status503ServiceUnavailable, "Unavailable", "The uploads folder is not set up correctly");
        }

        // Without its drive, there is no way to know which names are taken
        if (!locations.Any(l => UploadOverlay.IsSameOrUnder(folder.Path, l) && Directory.Exists(l)))
        {
            throw new UploadException(StatusCodes.Status503ServiceUnavailable, "NoDrive", "The drive of this library is not connected");
        }

        _folderPaths[folderId] = folder.Path;
        return (user, folder);
    }

    // The closest library that the user can open, because a library can be inside another one
    private string? GetLibraryName(User user, string path)
        => _libraryManager.GetUserRootFolder().GetChildren(user, true).OfType<CollectionFolder>()
            .SelectMany(l => l.PhysicalLocations.Select(p => (l.Name, Path: Path.TrimEndingDirectorySeparator(p))))
            .Where(l => UploadOverlay.IsSameOrUnder(path, l.Path))
            .OrderByDescending(l => l.Path.Length)
            .Select(l => l.Name)
            .FirstOrDefault();

    private string[] GetLibraryLocations()
        => _libraryManager.GetVirtualFolders().SelectMany(f => f.Locations).Select(Path.TrimEndingDirectorySeparator).ToArray();

    private (string LibraryFolder, string UploadFolder, string Name) GetPaths(User user, Folder folder, string name)
    {
        var parts = name.Split('/');
        var libraryFolder = Path.GetFullPath(Path.Combine([folder.Path, .. parts[..^1]]));
        var uploadFolder = Path.GetFullPath(UploadOverlay.GetUploadFolder(libraryFolder, GetLibraryLocations(), user.Id, user.Username));
        if (!UploadOverlay.IsSameOrUnder(libraryFolder, Path.TrimEndingDirectorySeparator(folder.Path))
            || !UploadOverlay.IsSameOrUnder(uploadFolder, UploadOverlay.GetUserFolder(user.Id)!))
        {
            throw new UploadException(StatusCodes.Status400BadRequest, "BadName", "This name leads out of the folder");
        }

        return (libraryFolder, uploadFolder, parts[^1]);
    }

    private async Task<string> FinishAsync(User user, Folder folder, PendingUpload upload)
    {
        var data = GetDataPath(upload.Id);
        bool isReadable;
        await _checkLock.WaitAsync().ConfigureAwait(false);
        try
        {
            isReadable = await UploadFileChecker.IsReadableAsync(data, Path.GetExtension(upload.Name), _mediaEncoder.EncoderPath, _mediaEncoder.ProbePath, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _checkLock.Release();
        }

        if (!isReadable)
        {
            Remove(upload.Id);
            _logger.LogWarning("Refused the upload {Name} of {User}: its content does not match its type", upload.Name, user.Username);
            throw new UploadException(StatusCodes.Status415UnsupportedMediaType, "Content", "This is not a readable " + Path.GetExtension(upload.Name)[1..].ToUpperInvariant() + " file");
        }

        if (upload.LastModified > 0 && upload.LastModified < DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeMilliseconds())
        {
            File.SetLastWriteTimeUtc(data, DateTimeOffset.FromUnixTimeMilliseconds(upload.LastModified).UtcDateTime);
        }

        var (libraryFolder, uploadFolder, name) = GetPaths(user, folder, upload.Name);
        await _namesLock.WaitAsync().ConfigureAwait(false);
        try
        {
            name = UploadOverlay.GetFreeName(libraryFolder, name);
            Directory.CreateDirectory(uploadFolder);
            File.Move(data, Path.Combine(uploadFolder, name), false);
            File.Delete(GetInfoPath(upload.Id));
        }
        finally
        {
            _namesLock.Release();
        }

        _logger.LogInformation("{User} uploaded {Path} ({Size} bytes)", user.Username, Path.Combine(uploadFolder, name), upload.Size);
        await _activityManager.CreateAsync(new ActivityLog(user.Username + " uploaded " + name, "MediaUploaded", user.Id)
        {
            ShortOverview = uploadFolder
        }).ConfigureAwait(false);
        return name;
    }
}
