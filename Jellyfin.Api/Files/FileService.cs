using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Authentication;
using MediaBrowser.Controller.Collections;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Controller.Persistence;
using MediaBrowser.Controller.Playlists;
using MediaBrowser.Controller.Providers;
using MediaBrowser.Model.Activity;
using MediaBrowser.Model.Entities;
using MediaBrowser.Model.IO;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Api.Files;

/// <summary>
/// Organizes the files in libraries. Deleted files go to Jellyfin Deleted on the same drive and can be put back.
/// </summary>
public sealed partial class FileService : IDisposable
{
    private const int ManyFiles = 100;
    private const int MaxPathLength = 240;
    private static readonly string[] _sidecarExtensions = [".xmp", ".aae", ".thm", ".lrv", ".srt", ".vtt", ".ass", ".ssa", ".sub", ".idx", ".sup", ".nfo", ".xml", ".json", ".txt", ".edl", ".bif", ".smi", ".gpx"];
    private static readonly TimeSpan _quick = TimeSpan.FromSeconds(2.5);

    private readonly ILogger<FileService> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IUserDataManager _userDataManager;
    private readonly IItemPersistenceService _persistence;
    private readonly IPlaylistManager _playlistManager;
    private readonly ICollectionManager _collectionManager;
    private readonly ILibraryMonitor _monitor;
    private readonly IMemoryService _memories;
    private readonly IActivityManager _activityManager;
    private readonly IFileSystem _fileSystem;
    private readonly FileJournal _journal;
    private readonly string _programData;
    private readonly ConcurrentDictionary<Guid, Job> _jobs = new();
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly Timer _gatherTimer;

    /// <summary>Initializes a new instance of the <see cref="FileService"/> class.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="userDataManager">The user data manager.</param>
    /// <param name="persistence">The database of items.</param>
    /// <param name="playlistManager">The playlist manager.</param>
    /// <param name="collectionManager">The collection manager.</param>
    /// <param name="monitor">The library monitor.</param>
    /// <param name="memories">The memories.</param>
    /// <param name="activityManager">The activity manager.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="paths">The application paths.</param>
    public FileService(
        ILogger<FileService> logger,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IUserDataManager userDataManager,
        IItemPersistenceService persistence,
        IPlaylistManager playlistManager,
        ICollectionManager collectionManager,
        ILibraryMonitor monitor,
        IMemoryService memories,
        IActivityManager activityManager,
        IFileSystem fileSystem,
        IApplicationPaths paths)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _userDataManager = userDataManager;
        _persistence = persistence;
        _playlistManager = playlistManager;
        _collectionManager = collectionManager;
        _monitor = monitor;
        _memories = memories;
        _activityManager = activityManager;
        _fileSystem = fileSystem;
        _programData = paths.ProgramDataPath;
        _journal = new(Path.Combine(paths.DataPath, "files"), logger);
        _gatherTimer = new(_ => GatherMemories());
    }

    /// <summary>Whether an item is a file or folder that this service takes care of.</summary>
    /// <param name="item">The item.</param>
    /// <returns>True for everything in libraries, and for files that a removed library has left in the database.</returns>
    public bool IsLibraryFile(BaseItem item)
        => item.SourceType == SourceType.Library && item is not (BoxSet or Playlist) && !string.IsNullOrEmpty(item.Path)
            && (item is CollectionFolder || UploadOverlay.IsUpload(item.Path) || FilePermissions.IsInLibrary(item.Path, GetLibraries())
                || (Path.Exists(item.Path) && !UploadOverlay.IsSameOrUnder(item.Path, _programData)));

    /// <summary>Whether only the database still knows a file or folder. Files on a drive that is not connected are not gone.</summary>
    /// <param name="item">The item.</param>
    /// <returns>True if the drive is there and the file is not.</returns>
    public static bool IsGone(BaseItem item)
        => !string.IsNullOrEmpty(item.Path) && !Path.Exists(item.Path) && Directory.Exists(Path.GetPathRoot(item.Path));

    /// <summary>Tells what would happen before something is deleted or moved.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The files.</param>
    /// <returns>The answer.</returns>
    public FileCheckDto Check(Guid userId, CheckFilesDto request)
    {
        var user = GetUser(userId);
        var (items, problems) = GetItems(user, request.ItemIds, request.DestinationId.HasValue);
        var sizes = items.Select(i => FileMover.Measure(GetMainPath(i, !request.DestinationId.HasValue))).ToArray();
        var files = sizes.Sum(s => s.Files);
        var bytes = sizes.Sum(s => s.Bytes);
        if (request.DestinationId is not { } destinationId)
        {
            return new(files, items.Count(i => i.IsFolder), bytes, GetConfirmation(items, files), [], problems, [], [], false);
        }

        var destination = GetFolder(user, destinationId);
        var moving = items.Where(i => !IsIn(i.Path, destination.Path)).ToArray();
        var taken = GetNames(destination.Path);
        var (gains, loses) = GetAccessChanges(moving.Select(i => i.Path).ToArray(), destination.Path);
        return new(
            files,
            items.Count(i => i.IsFolder),
            bytes,
            null,
            moving.Select(i => Path.GetFileName(i.Path)).Where(taken.Contains).Order(StringComparer.OrdinalIgnoreCase).ToArray(),
            problems,
            gains,
            loses,
            moving.Any(i => IsOtherDrive(i.Path, destination.Path)));
    }

    /// <summary>Moves files and folders to Jellyfin Deleted.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The files.</param>
    /// <param name="waitForEnd">Whether to wait however long it takes.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> DeleteAsync(Guid userId, DeleteFilesDto request, bool waitForEnd = false)
    {
        var user = GetUser(userId);
        var (items, problems) = GetItems(user, request.ItemIds, false);
        CheckAny(items, problems);
        var files = items.Sum(i => FileMover.Measure(GetMainPath(i, true)).Files);
        if (GetConfirmation(items, files) is { } confirm && !string.Equals(confirm, request.Confirm?.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            throw new FileException(StatusCodes.Status409Conflict, "Confirm", "That is a lot at once. Open Jellyfin in the browser and type \"" + confirm + "\" to delete it");
        }

        return RunAsync(user, waitForEnd, job =>
        {
            var targets = new DeletedNames(this);
            var entries = items.Where(i => FileMover.Exists(i.Path)).Select(item =>
            {
                var path = GetMainPath(item, true);
                return CreateEntry(item.Id, new() { From = path, To = targets.Add(path) }, GetSidecars(item, path, items), targets);
            }).ToList();
            return DoAsync(job, user, FileOperationKind.Delete, entries, problems);
        });
    }

    /// <summary>Moves files and folders to another folder.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The files and the folder.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> MoveAsync(Guid userId, MoveFilesDto request)
    {
        var user = GetUser(userId);
        var (items, problems) = GetItems(user, request.ItemIds, true);
        CheckAny(items, problems);
        var destination = GetFolder(user, request.DestinationId);
        foreach (var item in items.Where(i => i.IsFolder && UploadOverlay.IsSameOrUnder(destination.Path, i.Path)))
        {
            throw new FileException(StatusCodes.Status400BadRequest, "Inside", "\"" + Path.GetFileName(item.Path) + "\" can't be moved into itself");
        }

        return RunAsync(user, false, job =>
        {
            var targets = new DeletedNames(this);
            var names = GetNames(destination.Path);
            var entries = new List<FileEntry>();
            foreach (var item in items.Where(i => !IsIn(i.Path, destination.Path)))
            {
                if (FindName(names, Path.GetFileName(item.Path), item.IsFolder, request.SkipExisting) is not { } name)
                {
                    problems.Add(new(Path.GetFileName(item.Path), "The folder already has this name"));
                    continue;
                }

                entries.Add(CreateEntry(item.Id, new() { From = item.Path, To = Path.Combine(destination.Path, name) }, GetSidecars(item, item.Path, items), targets));
            }

            return DoAsync(job, user, FileOperationKind.Move, entries, problems);
        });
    }

    /// <summary>Renames a file or folder.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The new name.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> RenameAsync(Guid userId, RenameFileDto request)
    {
        var user = GetUser(userId);
        var (items, problems) = GetItems(user, [request.ItemId], true);
        CheckAny(items, problems);
        var item = items[0];
        var name = request.Name.Trim();
        var extension = item.IsFolder ? string.Empty : Path.GetExtension(item.Path);
        CheckName(name);
        if (!name.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
        {
            name += extension;
        }

        CheckName(name);
        var folder = Path.GetDirectoryName(item.Path)!;
        var newPath = Path.Combine(folder, name);
        CheckLength(newPath);
        return RunAsync(user, false, job =>
        {
            if (newPath == item.Path)
            {
                return DoAsync(job, user, FileOperationKind.Rename, [], []);
            }

            if (!newPath.Equals(item.Path, StringComparison.OrdinalIgnoreCase) && GetNames(folder).Contains(name))
            {
                throw new FileException(StatusCodes.Status409Conflict, "Exists", "This folder already has something with that name");
            }

            return DoAsync(job, user, FileOperationKind.Rename, [CreateEntry(item.Id, new() { From = item.Path, To = newPath }, GetSidecars(item, item.Path, items), null)], []);
        });
    }

    /// <summary>Makes a folder.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">Where, and its name.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> CreateFolderAsync(Guid userId, NewFolderDto request)
    {
        var user = GetUser(userId);
        var parent = GetFolder(user, request.ParentId);
        var name = request.Name.Trim();
        CheckName(name);
        var path = Path.Combine(parent.Path, name);
        CheckLength(path);
        return RunAsync(user, false, async job =>
        {
            if (GetNames(parent.Path).Contains(name))
            {
                throw new FileException(StatusCodes.Status409Conflict, "Exists", "This folder already has something with that name");
            }

            var operation = CreateOperation(user, FileOperationKind.NewFolder, [new() { IsFolder = true, State = FileEntryState.Done, Steps = [new() { To = path }] }]);
            try
            {
                Directory.CreateDirectory(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new FileException(StatusCodes.Status423Locked, "NotWritable", "Jellyfin isn't allowed to make a folder here");
            }

            await ListAsync(path).ConfigureAwait(false);
            operation.IsFinished = true;
            _journal.Save(operation);
            return operation;
        });
    }

    /// <summary>Moves uploads to the places in the library that they are meant for.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The uploads.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> MoveUploadsAsync(Guid userId, MoveUploadsDto request)
    {
        var user = GetUser(userId);
        var libraries = GetLibraries(user);
        var wanted = request.Keys.ToHashSet(StringComparer.Ordinal);
        FileInfo[] files;
        try
        {
            files = UploadOverlay.GetWaitingFiles().Where(f => wanted.Contains(GetUploadKey(f.FullName))).ToArray();
        }
        catch (Exception ex) when (ex is UploadsUnavailableException or IOException or UnauthorizedAccessException)
        {
            throw new FileException(StatusCodes.Status503ServiceUnavailable, "Unavailable", "The uploads folder is not available");
        }

        if (files.Any(f => !FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, f.FullName, libraries)) || !user.HasPermission(PermissionKind.EnableFileOrganizing))
        {
            throw NotAllowed();
        }

        var problems = new List<FileProblemDto>();
        foreach (var file in files.Where(f => !GetLocations(UploadOverlay.ToLibraryPath(f.FullName)).Any(Directory.Exists)))
        {
            problems.Add(new(file.Name, "The drive of this library is not connected"));
        }

        return RunAsync(user, false, job =>
        {
            var targets = new DeletedNames(this);
            var names = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            var entries = new List<FileEntry>();
            foreach (var file in files.Where(f => f.Exists && GetLocations(UploadOverlay.ToLibraryPath(f.FullName)).Any(Directory.Exists)))
            {
                var folder = UploadOverlay.ToLibraryPath(file.DirectoryName!);
                if (!names.TryGetValue(folder, out var taken))
                {
                    // Not the names of other uploads, because this is one of them
                    names[folder] = taken = Directory.Exists(folder) ? Directory.EnumerateFileSystemEntries(folder).Select(p => Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase) : new(StringComparer.OrdinalIgnoreCase);
                }

                if (FindName(taken, file.Name, false, request.SkipExisting) is not { } name)
                {
                    problems.Add(new(file.Name, "The folder already has this name"));
                    continue;
                }

                entries.Add(CreateEntry(_libraryManager.FindByPath(file.FullName, false)?.Id, new() { From = file.FullName, To = Path.Combine(folder, name) }, [], targets));
            }

            return DoAsync(job, user, FileOperationKind.MoveUploads, entries, problems);
        });
    }

    /// <summary>Gets the key of a waiting upload.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The key.</returns>
    public static string GetUploadKey(string path) => Path.GetRelativePath(UploadOverlay.Base!, path).Replace('\\', '/');

    /// <summary>Gets what is in Jellyfin Deleted.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>The files and folders that this user may see.</returns>
    public DeletedFilesDto GetDeleted(Guid userId)
    {
        var user = GetUser(userId);
        CheckHasAny(user, PermissionKind.EnableFileDeletion, PermissionKind.EnableFileErasing);
        var libraries = GetLibraries(user);
        var isAdministrator = user.HasPermission(PermissionKind.IsAdministrator);
        var drives = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var files = new List<DeletedFileDto>();
        foreach (var (operation, index, entry) in GetDeletedEntries())
        {
            var step = entry.Steps[0];
            var path = GetDeletedPath(operation, step)!;
            var drive = OperatingSystem.IsWindows() ? Path.GetPathRoot(path)! : path[..(path.IndexOf(FileMover.DeletedName, StringComparison.Ordinal) - 1)];
            if (!drives.TryGetValue(drive, out var isAvailable))
            {
                drives[drive] = isAvailable = drive.Length == 0 || Directory.Exists(drive);
            }

            // Somebody can have taken it out by hand
            if (IsPlaceAllowed(user, step.From, libraries) && (!isAvailable || FileMover.Exists(path)))
            {
                files.Add(new(GetKey(operation, index), Path.GetFileName(step.From), GetPlace(step.From), operation.UserName, operation.Time, entry.IsFolder, entry.Files, entry.Bytes, operation.Kind != FileOperationKind.Delete, isAvailable, isAdministrator ? path : null));
            }
        }

        return new(
            files,
            user.HasPermission(PermissionKind.EnableFileDeletion),
            user.HasPermission(PermissionKind.EnableFileErasing),
            isAdministrator ? drives.Keys.Select(d => Path.Combine(d.Length == 0 ? "/" : d, FileMover.DeletedName)).ToArray() : []);
    }

    /// <summary>Puts deleted files back where they were.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="ids">The deleted files.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> PutBackAsync(Guid userId, IReadOnlyList<string> ids)
    {
        var user = GetUser(userId);
        var sources = GetDeletedEntries().Where(e => e.Operation.Kind == FileOperationKind.Delete && ids.Contains(GetKey(e.Operation, e.Index))).ToArray();
        CheckReverse(user, sources);
        return RunAsync(user, false, job => ReverseAsync(job, user, FileOperationKind.PutBack, sources));
    }

    /// <summary>Erases deleted files for good.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="request">The deleted files and the password.</param>
    /// <param name="remoteEndPoint">Where the request comes from.</param>
    /// <returns>The job.</returns>
    public async Task<FileJobDto> EraseAsync(Guid userId, EraseFilesDto request, string remoteEndPoint)
    {
        var user = GetUser(userId);
        CheckHasAny(user, PermissionKind.EnableFileErasing);
        var libraries = GetLibraries(user);
        var sources = GetDeletedEntries().Where(e => request.Ids.Contains(GetKey(e.Operation, e.Index))).ToArray();
        if (sources.Any(s => !IsPlaceAllowed(user, s.Entry.Steps[0].From, libraries)))
        {
            throw NotAllowed();
        }

        try
        {
            // Wrong passwords count as failed sign-ins, so guessing locks the account
            if (await _userManager.AuthenticateUser(user.Username, request.Password ?? string.Empty, remoteEndPoint, false).ConfigureAwait(false) is null)
            {
                throw new AuthenticationException();
            }
        }
        catch (Exception ex) when (ex is AuthenticationException or MediaBrowser.Controller.Net.SecurityException)
        {
            throw new FileException(StatusCodes.Status403Forbidden, "Password", "The password is wrong");
        }

        return await RunAsync(user, false, async job =>
        {
            var operation = CreateOperation(user, FileOperationKind.Erase, sources.Select(s => new FileEntry
            {
                IsFolder = s.Entry.IsFolder,
                Files = s.Entry.Files,
                Bytes = s.Entry.Bytes,
                Source = GetKey(s.Operation, s.Index),
                Steps = s.Entry.Steps.Select(p => new FileStep { From = p.From, To = string.Empty }).ToArray()
            }).ToArray());
            _journal.Save(operation);
            for (var i = 0; i < sources.Length; i++)
            {
                var (source, _, sourceEntry) = sources[i];
                try
                {
                    foreach (var path in sourceEntry.Steps.Select(s => GetDeletedPath(source, s)).OfType<string>())
                    {
                        FileMover.Erase(path);
                    }

                    sourceEntry.IsErased = true;
                    operation.Entries[i].State = FileEntryState.Done;
                }
                catch (FileException ex)
                {
                    (operation.Entries[i].State, operation.Entries[i].Error) = (FileEntryState.Failed, ex.Message);
                }

                job.Percent = (i + 1) * 100 / sources.Length;
                _journal.Save(source);
            }

            operation.IsFinished = true;
            _journal.Save(operation);
            _logger.LogInformation("{User} erased {Count} deleted files for good", user.Username, operation.Entries.Count(e => e.State == FileEntryState.Done));
            await LogActivityAsync(user, operation).ConfigureAwait(false);
            return operation;
        }).ConfigureAwait(false);
    }

    /// <summary>Gets what was done, the newest first.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>What this user may see.</returns>
    public IReadOnlyList<FileOperationDto> GetHistory(Guid userId)
    {
        var user = GetUser(userId);
        CheckHasAny(user, PermissionKind.EnableFileOrganizing, PermissionKind.EnableFileDeletion, PermissionKind.EnableFileErasing);
        var libraries = GetLibraries(user);
        return _journal.GetAll()
            .Where(o => o.IsFinished && o.Entries.Count > 0 && o.Entries.All(e => IsPlaceAllowed(user, GetPlacePath(e), libraries)))
            .Take(200)
            .Select(o => ToDto(user, o, libraries))
            .ToArray();
    }

    /// <summary>Undoes an operation.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The operation.</param>
    /// <returns>The job.</returns>
    public Task<FileJobDto> UndoAsync(Guid userId, Guid id)
    {
        var user = GetUser(userId);
        var operation = _journal.Get(id) ?? throw new FileException(StatusCodes.Status404NotFound, "Unknown", "This isn't in the history anymore");
        var sources = operation.Entries.Select((e, i) => (operation, i, e)).Where(e => CanReverse(operation, e.e)).ToArray();
        CheckReverse(user, sources);
        return RunAsync(user, false, async job =>
        {
            if (operation.Kind != FileOperationKind.NewFolder)
            {
                return await ReverseAsync(job, user, operation.Kind == FileOperationKind.Delete ? FileOperationKind.PutBack : FileOperationKind.Undo, sources).ConfigureAwait(false);
            }

            var path = operation.Entries[0].Steps[0].To;
            var folder = _libraryManager.FindByPath(path, true);
            try
            {
                if (Directory.Exists(path))
                {
                    // Fails if there is anything in it
                    Directory.Delete(path);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new FileException(StatusCodes.Status409Conflict, "NotEmpty", "The folder isn't empty anymore. Delete it instead");
            }

            if (folder is not null)
            {
                _libraryManager.DeleteItem(folder, new DeleteOptions { DeleteFileLocation = false }, true);
            }

            operation.Entries[0].IsUndone = true;
            _journal.Save(operation);
            var undo = CreateOperation(user, FileOperationKind.Undo, [new() { IsFolder = true, State = FileEntryState.Done, Source = GetKey(operation, 0), Steps = [new() { From = path }] }]);
            undo.IsFinished = true;
            _journal.Save(undo);
            return undo;
        });
    }

    /// <summary>Gets how far a job is.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The job.</param>
    /// <returns>How far it is.</returns>
    public FileJobDto GetJob(Guid userId, Guid id)
        => ToDto(GetUser(userId), FindJob(userId, id));

    /// <summary>Stops a job after the file that it is at. What is done stays done.</summary>
    /// <param name="userId">The user.</param>
    /// <param name="id">The job.</param>
    public void CancelJob(Guid userId, Guid id) => FindJob(userId, id).IsCanceled = true;

    /// <summary>Finishes what was under way when the server stopped.</summary>
    /// <returns>A <see cref="Task"/> representing the asynchronous operation.</returns>
    public async Task RecoverAsync()
    {
        await _lock.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var operation in _journal.GetAll().Where(o => !o.IsFinished).Reverse().ToArray())
            {
                if (operation.Kind != FileOperationKind.Erase)
                {
                    var states = operation.Entries.Where(e => e.State != FileEntryState.Failed).Select(e => (Entry: e, IsMoved: e.Steps.Select(FileMover.Recover).ToArray())).ToArray();
                    if (states.Any(s => s.IsMoved.Contains(null)))
                    {
                        _logger.LogWarning("The file operation {Id} goes on when its drive is connected again", operation.Id);
                        continue;
                    }

                    foreach (var (entry, isMoved) in states)
                    {
                        entry.State = isMoved[0] == true ? FileEntryState.Done : FileEntryState.Failed;
                        entry.Error = isMoved[0] == true ? null : "Jellyfin stopped before this was done";
                    }

                    await FollowAsync(operation, states.Select(s => s.Entry).Where(e => e.State == FileEntryState.Done).ToArray()).ConfigureAwait(false);
                    await RestoreAsync(operation).ConfigureAwait(false);
                }
                else
                {
                    foreach (var entry in operation.Entries.Where(e => e.State == FileEntryState.Waiting))
                    {
                        (entry.State, entry.Error) = (FileEntryState.Failed, "Jellyfin stopped before this was done");
                    }
                }

                operation.IsFinished = true;
                _journal.Save(operation);
                _logger.LogInformation("Finished the file operation {Id} that a restart had interrupted", operation.Id);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _lock.Dispose();
        _gatherTimer.Dispose();
    }

    [GeneratedRegex(@"^\d{4}-\d{2}(-\d{2})?\s*\S")]
    private static partial Regex EventRegex();

    private static FileException NotAllowed() => new(StatusCodes.Status403Forbidden, "NotAllowed", "You are not allowed to do this here");

    private static string GetKey(FileOperation operation, int index) => operation.Id.ToString("N") + "-" + index;

    private static bool IsIn(string path, string folder) => string.Equals(Path.GetDirectoryName(path), folder, StringComparison.OrdinalIgnoreCase);

    private static bool IsOtherDrive(string from, string to) => !string.Equals(FileMover.GetDrive(from), FileMover.GetDrive(to), StringComparison.OrdinalIgnoreCase);

    // Where a deleted file is now. After a move to another drive, that is the original.
    private static string? GetDeletedPath(FileOperation operation, FileStep step) => operation.Kind == FileOperationKind.Delete ? step.To : step.Original;

    // The place in the library that decides who may see an entry
    private static string GetPlacePath(FileEntry entry)
    {
        var step = entry.Steps[0];
        return step.From.Length == 0 || IsDeletedPath(step.From) ? step.To : step.From;
    }

    private static bool IsDeletedPath(string path) => path.Contains(Path.DirectorySeparatorChar + FileMover.DeletedName + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private static bool CanReverse(FileOperation operation, FileEntry entry)
        => operation.Kind is FileOperationKind.Delete or FileOperationKind.Move or FileOperationKind.Rename or FileOperationKind.NewFolder or FileOperationKind.MoveUploads
            && entry is { State: FileEntryState.Done, IsUndone: false }
            && !(operation.Kind == FileOperationKind.Delete && entry.IsErased);

    private static HashSet<string> GetNames(string folder)
    {
        var folders = UploadOverlay.Base is null || !UploadOverlay.IsAvailable ? [folder] : UploadOverlay.GetMirrors(folder).Append(folder);
        return folders.Where(Directory.Exists).SelectMany(Directory.EnumerateFileSystemEntries).Select(p => Path.GetFileName(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    // Finds a free name and takes it
    private static string? FindName(HashSet<string> taken, string name, bool isFolder, bool skipExisting)
    {
        var free = name;
        for (var i = 2; !taken.Add(free); i++)
        {
            if (skipExisting)
            {
                return null;
            }

            free = FileMover.GetNumberedName(name, i, isFolder);
        }

        return free;
    }

    private static void CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 200 || name[0] is '.' or ' ' || name[^1] is '.' or ' '
            || name.Any(c => char.IsControl(c) || "/\\:*?\"<>|".Contains(c, StringComparison.Ordinal))
            || UploadOverlay.IsReservedName(name))
        {
            throw new FileException(StatusCodes.Status400BadRequest, "BadName", "Windows can't use this name. Leave out / \\ : * ? \" < > | and a dot at the start or end");
        }
    }

    private static void CheckLength(string path)
    {
        if (OperatingSystem.IsWindows() && path.Length > MaxPathLength)
        {
            throw new FileException(StatusCodes.Status400BadRequest, "BadName", "The name with its folders is too long for Windows");
        }
    }

    private static void CheckAny(IReadOnlyList<BaseItem> items, IReadOnlyList<FileProblemDto> problems)
    {
        if (items.Count == 0)
        {
            throw new FileException(StatusCodes.Status403Forbidden, "Problem", problems.Count > 0 ? problems[0].Problem : "It isn't there anymore");
        }
    }

    private static void CheckHasAny(User user, params PermissionKind[] permissions)
    {
        if (!permissions.Any(user.HasPermission))
        {
            throw NotAllowed();
        }
    }

    private static string? GetConfirmation(IReadOnlyList<BaseItem> items, int files)
    {
        var folder = items.FirstOrDefault(i => i.IsFolder);
        return items.Count == 1 && folder is not null && files > 0 && (files > ManyFiles || EventRegex().IsMatch(Path.GetFileName(folder.Path))) ? Path.GetFileName(folder.Path)
            : files > ManyFiles || items.Any(i => i.IsFolder && EventRegex().IsMatch(Path.GetFileName(i.Path))) ? files.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : null;
    }

    // Films and shows take their folder with them, home videos and photos don't
    private static string GetMainPath(BaseItem item, bool isDeleting)
        => isDeleting && item is Video && !UploadOverlay.IsUpload(item.Path) && item.GetDeletePaths().First() is { IsDirectory: true } folder ? folder.FullName : item.Path;

    // Files such as subtitles that belong to a photo or video by their name. Another photo or video with the same name keeps those that belong to both.
    private static List<(string Path, string Suffix)> GetSidecars(BaseItem item, string path, IReadOnlyList<BaseItem> selected)
    {
        if (item.IsFolder || UploadOverlay.IsUpload(path) || !File.Exists(path))
        {
            return [];
        }

        var folder = Path.GetDirectoryName(path)!;
        var name = Path.GetFileName(path);
        var stem = Path.GetFileNameWithoutExtension(path);
        var result = new List<(string, string)>();
        var isShared = false;
        foreach (var other in Directory.EnumerateFiles(folder, stem + "*").Where(p => p != path))
        {
            var otherName = Path.GetFileName(other);
            var rest = otherName[stem.Length..];
            var extension = Path.GetExtension(otherName);
            if (_sidecarExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
            {
                if (rest.StartsWith('.'))
                {
                    result.Add((other, rest));
                }
            }
            else if (item is Video && SidecarImageRegex().IsMatch(rest))
            {
                result.Add((other, rest));
            }
            else if (rest.Equals(extension, StringComparison.OrdinalIgnoreCase) && selected.All(i => i.Path != other))
            {
                isShared = true;
            }
        }

        return isShared ? result.Where(r => Path.GetFileName(r.Item1).StartsWith(name + ".", StringComparison.OrdinalIgnoreCase)).ToList() : result;
    }

    [GeneratedRegex(@"^-(poster|thumb|fanart|landscape|cover|backdrop|banner|logo|clearart)\.(jpe?g|png|webp)$", RegexOptions.IgnoreCase)]
    private static partial Regex SidecarImageRegex();

    private static FileEntry CreateEntry(Guid? itemId, FileStep main, List<(string Path, string Suffix)> sidecars, DeletedNames? deleted)
    {
        var toFolder = Path.GetDirectoryName(main.To)!;
        var toStem = Path.GetFileNameWithoutExtension(main.To);
        FileStep[] steps = [main, .. sidecars.Select(s => new FileStep { From = s.Path, To = Path.Combine(toFolder, toStem + s.Suffix) })];
        var (files, bytes) = (0, 0L);
        foreach (var step in steps)
        {
            var size = FileMover.Measure(step.From);
            (files, bytes) = (files + size.Files, bytes + size.Bytes);
            if (deleted is not null && IsOtherDrive(step.From, step.To))
            {
                step.Original = deleted.Add(step.From);
            }
        }

        return new() { ItemId = itemId, IsFolder = Directory.Exists(main.From), Steps = steps, Files = files, Bytes = bytes };
    }

    private static FileOperation CreateOperation(User user, FileOperationKind kind, IReadOnlyList<FileEntry> entries)
        => new() { Kind = kind, UserId = user.Id, UserName = user.Username, Entries = entries };

    private User GetUser(Guid userId)
        => (userId.Equals(Guid.Empty) ? null : _userManager.GetUserById(userId)) ?? throw new FileException(StatusCodes.Status403Forbidden, "NotAllowed", "Only a signed-in user can change files");

    private List<Folder> GetLibraries() => _libraryManager.GetUserRootFolder().Children.OfType<Folder>().ToList();

    private List<Folder> GetLibraries(User user) => _libraryManager.GetUserRootFolder().GetChildren(user, true).OfType<Folder>().ToList();

    private IEnumerable<string> GetLocations(string path)
        => GetLibraries().OfType<CollectionFolder>().SelectMany(FilePermissions.GetLocations).Where(l => UploadOverlay.IsSameOrUnder(path, l));

    private bool IsPlaceAllowed(User user, string path, IReadOnlyCollection<Folder> libraries)
        => FilePermissions.IsAllowed(user, PermissionKind.EnableFileDeletion, path, libraries)
            || FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, path, libraries)
            || FilePermissions.IsAllowed(user, PermissionKind.EnableFileErasing, path, libraries);

    private (List<BaseItem> Items, List<FileProblemDto> Problems) GetItems(User user, IReadOnlyList<Guid> ids, bool isOrganizing)
    {
        var all = GetLibraries();
        var visible = GetLibraries(user);
        var problems = new List<FileProblemDto>();
        var items = new List<BaseItem>();
        foreach (var id in ids.Distinct())
        {
            var item = _libraryManager.GetItemById<BaseItem>(id, user);
            if (item is null)
            {
                problems.Add(new(string.Empty, "It isn't there anymore"));
            }
            else if (GetProblem(user, item, isOrganizing, visible, all) is { } problem)
            {
                problems.Add(new(item.Name, problem));
            }
            else
            {
                items.Add(item);
            }
        }

        // A folder takes everything in it along
        var folders = items.Where(i => i.IsFolder).Select(i => i.Path).ToArray();
        items.RemoveAll(i => folders.Any(f => i.Path.Length > f.Length && UploadOverlay.IsSameOrUnder(UploadOverlay.ToLibraryPath(i.Path), f)));
        return (items, problems);
    }

    private string? GetProblem(User user, BaseItem item, bool isOrganizing, List<Folder> visible, List<Folder> all)
    {
        const string NoPermission = "You are not allowed to do this here";
        if (item is CollectionFolder or UserView)
        {
            return "The main folder of a library has to stay";
        }

        if (!IsLibraryFile(item))
        {
            return NoPermission;
        }

        if (isOrganizing)
        {
            if (!FilePermissions.IsPhotoOrFolder(item))
            {
                return "Only photos, home videos and their folders can be moved and renamed";
            }

            if (!FilePermissions.CanOrganize(user, item, visible))
            {
                return NoPermission;
            }

            if (UploadOverlay.IsUpload(item.Path))
            {
                return "It isn't in the library yet. Move it into the library first, on the Unsynced page";
            }
        }
        else if (!UploadOverlay.IsUploadOf(item.Path, user.Id) && !FilePermissions.IsAllowed(user, PermissionKind.EnableFileDeletion, item.Path, visible))
        {
            return NoPermission;
        }

        var path = GetMainPath(item, !isOrganizing);
        if (FilePermissions.IsProtected(path, all))
        {
            return "It is the main folder of a library, or has one in it";
        }

        try
        {
            if (Directory.Exists(path) && UploadOverlay.HasUploads(path))
            {
                return "It has uploads that aren't in the library yet. Move them into the library on the Unsynced page first";
            }
        }
        catch (UploadsUnavailableException)
        {
            return "The uploads folder is not available, so nobody knows if uploads belong to it";
        }

        return FileMover.Exists(path) ? null
            : item.IsFolder && UploadOverlay.IsAvailable && UploadOverlay.HasUploads(path) ? "It has uploads that aren't in the library yet. Move them into the library on the Unsynced page first"
            : "It isn't there anymore, or its drive is not connected";
    }

    // The folder to move something to, or to make a folder in
    private Folder GetFolder(User user, Guid id)
    {
        CheckHasAny(user, PermissionKind.EnableFileOrganizing);
        var item = _libraryManager.GetItemById<BaseItem>(id, user);
        if (item is UserView view)
        {
            item = _libraryManager.GetItemById<BaseItem>(view.DisplayParentId, user);
        }

        if (item is not Folder folder || !FilePermissions.CanOrganize(user, folder, GetLibraries(user)))
        {
            throw NotAllowed();
        }

        if (folder is CollectionFolder library)
        {
            // A library can have several folders. Take the first one that is there and that the user may change.
            var visible = GetLibraries(user);
            folder = library.GetPhysicalFolders().FirstOrDefault(f => Directory.Exists(f.Path) && FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, f.Path, visible))
                ?? throw new FileException(StatusCodes.Status503ServiceUnavailable, "NoDrive", "The drive of this library is not connected");
        }

        return GetLocations(folder.Path).Any(Directory.Exists) ? folder
            : throw new FileException(StatusCodes.Status503ServiceUnavailable, "NoDrive", "The drive of this library is not connected");
    }

    private (string[] Gains, string[] Loses) GetAccessChanges(string[] sources, string destination)
    {
        var libraries = GetLibraries();
        var target = FilePermissions.GetLibraries(destination, libraries).ToArray();
        var origins = sources.Select(s => FilePermissions.GetLibraries(s, libraries).ToArray()).DistinctBy(l => string.Join(',', l.Select(f => f.Id))).ToArray();
        static bool CanOpen(User user, CollectionFolder[] folders)
            => user.HasPermission(PermissionKind.EnableAllFolders) || folders.Any(f => user.GetPreferenceValues<Guid>(PreferenceKind.EnabledFolders).Contains(f.Id));
        var users = _userManager.GetUsers().OrderBy(u => u.Username, StringComparer.OrdinalIgnoreCase).ToArray();
        return (
            users.Where(u => CanOpen(u, target) && origins.Any(o => !CanOpen(u, o))).Select(u => u.Username).ToArray(),
            users.Where(u => !CanOpen(u, target) && origins.Any(o => CanOpen(u, o))).Select(u => u.Username).ToArray());
    }

    // The name of the library and the folders below it
    private string GetPlace(string path)
    {
        var folder = UploadOverlay.ToLibraryPath(Path.GetDirectoryName(path)!);
        var closest = GetLibraries().OfType<CollectionFolder>()
            .SelectMany(l => FilePermissions.GetLocations(l).Select(p => (l.Name, Path: p)))
            .Where(l => UploadOverlay.IsSameOrUnder(folder, l.Path))
            .OrderByDescending(l => l.Path.Length)
            .FirstOrDefault();
        return closest.Path is null ? Path.GetFileName(folder)
            : string.Join(" / ", folder[closest.Path.Length..].Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries).Prepend(closest.Name));
    }

    private IEnumerable<(FileOperation Operation, int Index, FileEntry Entry)> GetDeletedEntries()
        => _journal.GetAll().SelectMany(o => o.Entries.Select((e, i) => (o, i, e)))
            .Where(e => e.e is { State: FileEntryState.Done, IsErased: false }
                && GetDeletedPath(e.o, e.e.Steps[0]) is not null
                && !(e.o.Kind == FileOperationKind.Delete && e.e.IsUndone));

    private void CheckReverse(User user, IReadOnlyCollection<(FileOperation Operation, int Index, FileEntry Entry)> sources)
    {
        if (sources.Count == 0)
        {
            throw new FileException(StatusCodes.Status404NotFound, "Unknown", "There is nothing left to undo");
        }

        var libraries = GetLibraries(user);
        if (sources.Any(s => !IsReverseAllowed(user, s.Operation, s.Entry, libraries)))
        {
            throw NotAllowed();
        }
    }

    private static bool IsReverseAllowed(User user, FileOperation operation, FileEntry entry, IReadOnlyCollection<Folder> libraries)
    {
        var (from, to) = (entry.Steps[0].From, entry.Steps[0].To);
        return operation.Kind == FileOperationKind.Delete
            ? FilePermissions.IsAllowed(user, PermissionKind.EnableFileDeletion, from, libraries) || UploadOverlay.IsUploadOf(from, user.Id)
            : (from.Length == 0 || FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, from, libraries))
                && FilePermissions.IsAllowed(user, PermissionKind.EnableFileOrganizing, to, libraries);
    }

    private Task<FileOperation> ReverseAsync(Job job, User user, FileOperationKind kind, IReadOnlyList<(FileOperation Operation, int Index, FileEntry Entry)> sources)
    {
        var problems = new List<FileProblemDto>();
        var entries = new List<FileEntry>();
        var names = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var deleted = new DeletedNames(this);

        // The last ones first, because a later one can be in a folder that an earlier one is about
        foreach (var (operation, index, entry) in sources.Reverse())
        {
            var step = entry.Steps[0];
            var name = Path.GetFileName(step.From);
            var folder = Path.GetDirectoryName(step.From)!;
            if (!FileMover.Exists(step.To))
            {
                problems.Add(new(name, "It isn't there anymore, or its drive is not connected"));
                continue;
            }

            if (!Directory.Exists(FileMover.GetDrive(folder)) || !(UploadOverlay.IsUpload(folder) ? UploadOverlay.IsAvailable : GetLocations(folder).Any(Directory.Exists)))
            {
                problems.Add(new(name, "The drive of its old folder is not connected"));
                continue;
            }

            if (!names.TryGetValue(folder, out var taken))
            {
                names[folder] = taken = GetNames(UploadOverlay.ToLibraryPath(folder));
                if (UploadOverlay.IsUpload(folder))
                {
                    // An upload that goes back leaves its name in the library
                    taken.ExceptWith(sources.Select(s => s.Entry.Steps[0].To).Where(p => IsIn(p, UploadOverlay.ToLibraryPath(folder))).Select(p => Path.GetFileName(p)));
                }
            }

            // With only another letter case, the name is taken by the file itself
            var isSame = step.From.Equals(step.To, StringComparison.OrdinalIgnoreCase);
            var free = isSame ? name : FindName(taken, name, entry.IsFolder, false)!;
            var (fromStem, toStem) = (Path.GetFileNameWithoutExtension(step.To), Path.GetFileNameWithoutExtension(name));
            var sidecars = entry.Steps.Skip(1).Where(s => File.Exists(s.To)).Select(s => (s.To, Path.GetFileName(s.From)[toStem.Length..])).ToList();
            var created = CreateEntry(entry.ItemId, new() { From = step.To, To = Path.Combine(folder, free) }, sidecars, deleted);
            created.Source = GetKey(operation, index);
            entries.Add(created);
        }

        return DoAsync(job, user, kind, entries, problems);
    }

    // Moves the files, and keeps the library up to date
    private async Task<FileOperation> DoAsync(Job job, User user, FileOperationKind kind, IReadOnlyList<FileEntry> entries, IReadOnlyList<FileProblemDto> problems)
    {
        var operation = CreateOperation(user, kind, entries);
        foreach (var target in entries.Where(e => e.Steps[0].Original is not null).GroupBy(e => FileMover.GetDrive(e.Steps[0].To)))
        {
            FileMover.CheckFreeSpace(target.Key, target.Sum(e => e.Bytes));
        }

        if (entries.Count > 0)
        {
            if (kind != FileOperationKind.PutBack)
            {
                _journal.SaveItems(operation.Id, _persistence.GetSavedItems(entries.SelectMany(e => _persistence.GetIdsByPath(e.Steps[0].From, e.IsFolder)).Distinct().ToArray()));
            }

            _journal.Save(operation);
        }

        var isCopying = entries.Any(e => e.Steps[0].Original is not null);
        var (total, done) = (Math.Max(1, isCopying ? entries.Sum(e => e.Bytes) : entries.Count), 0L);
        var waiting = new List<FileEntry>();
        var lastFollow = DateTime.UtcNow;
        foreach (var entry in entries)
        {
            var start = done;
            MoveEntry(job, entry, bytes =>
            {
                done += bytes;
                job.Percent = (int)Math.Min(99, done * 100 / total);
            });
            done = start + (isCopying ? entry.Bytes : 1);
            job.Percent = (int)Math.Min(99, done * 100 / total);
            if (entry.State == FileEntryState.Done)
            {
                waiting.Add(entry);
            }

            if (waiting.Count >= 500 || DateTime.UtcNow - lastFollow > TimeSpan.FromSeconds(10))
            {
                _journal.Save(operation);
                await FollowAsync(operation, waiting).ConfigureAwait(false);
                waiting.Clear();
                lastFollow = DateTime.UtcNow;
            }
        }

        if (entries.Count > 0)
        {
            _journal.Save(operation);
            await FollowAsync(operation, waiting).ConfigureAwait(false);
            if (kind == FileOperationKind.PutBack)
            {
                await RestoreAsync(operation).ConfigureAwait(false);
            }
        }

        // What wasn't tried is part of the result, but there is nothing to undo about it
        operation.Entries = [.. entries, .. problems.Select(p => new FileEntry { State = FileEntryState.Failed, Error = p.Problem, Steps = [new() { From = p.Name }] })];
        operation.IsFinished = true;
        if (entries.Any(e => e.State == FileEntryState.Done))
        {
            _journal.Save(new() { Id = operation.Id, Kind = kind, UserId = operation.UserId, UserName = operation.UserName, Time = operation.Time, IsFinished = true, Entries = entries });
            await LogActivityAsync(user, operation).ConfigureAwait(false);
        }
        else if (entries.Count > 0)
        {
            _journal.Save(new() { Id = operation.Id, Kind = kind, UserId = operation.UserId, UserName = operation.UserName, Time = operation.Time, IsFinished = true, Entries = entries });
        }

        return operation;
    }

    private void MoveEntry(Job job, FileEntry entry, Action<long> progress)
    {
        for (var i = 0; i < entry.Steps.Count; i++)
        {
            var step = entry.Steps[i];
            if (i == 0 && job.IsCanceled)
            {
                (entry.State, entry.Error) = (FileEntryState.Failed, "Stopped before this was done");
                return;
            }

            _monitor.ReportFileSystemChangeBeginning(step.From);
            _monitor.ReportFileSystemChangeBeginning(step.To);
            try
            {
                FileMover.Move(step, progress, job.Token);
                entry.State = FileEntryState.Done;
            }
            catch (Exception ex) when (ex is FileException or OperationCanceledException)
            {
                _logger.LogWarning("Unable to move {From} to {To}: {Reason}", step.From, step.To, ex.Message);
                if (i == 0)
                {
                    (entry.State, entry.Error) = (FileEntryState.Failed, ex is FileException ? ex.Message : "Stopped before this was done");
                    return;
                }

                entry.Error = Path.GetFileName(step.From) + " stayed behind";
            }
            finally
            {
                _monitor.ReportFileSystemChangeComplete(step.From, false);
                _monitor.ReportFileSystemChangeComplete(step.To, false);
            }

            _logger.LogInformation("Moved {From} to {To}", step.From, step.To);
        }
    }

    // Brings the library up to date with files that were moved
    private async Task FollowAsync(FileOperation operation, IReadOnlyList<FileEntry> entries)
    {
        if (entries.Count == 0)
        {
            return;
        }

        if (operation.Kind == FileOperationKind.Delete)
        {
            Forget(entries);
        }
        else if (operation.Kind != FileOperationKind.PutBack)
        {
            var moved = new List<MovedPath>();
            foreach (var group in entries.GroupBy(e => UploadOverlay.ToLibraryPath(Path.GetDirectoryName(e.Steps[0].To)!)))
            {
                if (await ListFolderAsync(group.Key).ConfigureAwait(false) is { } parent)
                {
                    moved.AddRange(group.Select(e => new MovedPath(e.IsFolder, parent, e.Steps.Select(s => KeyValuePair.Create(s.From, s.To)).ToArray())));
                }
            }

            var ids = await _libraryManager.FollowMovesAsync(moved).ConfigureAwait(false);
            _memories.Move(ids.Where(i => !i.Key.Equals(i.Value)).ToDictionary());
            foreach (var entry in entries.Where(e => e.ItemId.HasValue))
            {
                entry.ItemId = ids.GetValueOrDefault(entry.ItemId!.Value, entry.ItemId.Value);
            }
        }

        foreach (var entry in entries.Where(e => e.Source is not null))
        {
            var parts = entry.Source!.Split('-');
            if (_journal.Get(Guid.ParseExact(parts[0], "N")) is { } source)
            {
                source.Entries[int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture)].IsUndone = true;
            }
        }

        foreach (var source in entries.Where(e => e.Source is not null).Select(e => Guid.ParseExact(e.Source!.Split('-')[0], "N")).Distinct())
        {
            if (_journal.Get(source) is { } sourceOperation)
            {
                _journal.Save(sourceOperation);
            }
        }

        // Reading a folder with thousands of photos again takes seconds, so only do it for files that the library doesn't have yet
        var folders = entries.Select(e => e.Steps[0].To).Where(p => !IsDeletedPath(p) && _libraryManager.FindByPath(p, null) is null)
            .Select(p => UploadOverlay.ToLibraryPath(Path.GetDirectoryName(p)!)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var folder in folders)
        {
            if (await ListFolderAsync(folder).ConfigureAwait(false) is { } item)
            {
                await ValidateAsync(item, false).ConfigureAwait(false);
            }
        }

        // The first photos turn a folder into an album and give it a picture
        foreach (var path in entries.Select(e => e.Steps[0].To).Where(p => !IsDeletedPath(p) && !UploadOverlay.IsUpload(p)).Select(p => Path.GetDirectoryName(p)!).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (_libraryManager.FindByPath(path, true) is not Folder folder)
            {
                continue;
            }

            _memories.Move(_libraryManager.ConvertToAlbum(folder));
            if (_libraryManager.FindByPath(path, true) is { } album && !album.HasImage(ImageType.Primary))
            {
                await album.RefreshMetadata(new MetadataRefreshOptions(new DirectoryService(_fileSystem)) { ImageRefreshMode = MetadataRefreshMode.FullRefresh }, CancellationToken.None).ConfigureAwait(false);
            }
        }

        if (operation.Kind == FileOperationKind.PutBack)
        {
            foreach (var path in entries.Where(e => e.IsFolder).Select(e => e.Steps[0].To))
            {
                if (_libraryManager.FindByPath(path, true) is Folder folder)
                {
                    await ValidateAsync(folder, true).ConfigureAwait(false);
                }
            }
        }

        foreach (var entry in entries)
        {
            var from = entry.Steps[0].From;
            if (IsDeletedPath(from))
            {
                FileMover.RemoveEmptyFolders(Path.GetDirectoryName(from)!, from[..(from.IndexOf(FileMover.DeletedName, StringComparison.OrdinalIgnoreCase) + FileMover.DeletedName.Length)]);
            }
            else if (UploadOverlay.IsUpload(from))
            {
                FileMover.RemoveEmptyFolders(Path.GetDirectoryName(from)!, string.Join(Path.DirectorySeparatorChar, from.Split(Path.DirectorySeparatorChar)[..(UploadOverlay.Base!.Split(Path.DirectorySeparatorChar).Length + 2)]));
            }
        }

        _gatherTimer.Change(TimeSpan.FromSeconds(30), Timeout.InfiniteTimeSpan);
    }

    // Takes deleted files out of the library
    private void Forget(IReadOnlyList<FileEntry> entries)
    {
        var items = entries.Where(e => e.ItemId.HasValue).Select(e => _libraryManager.GetItemById(e.ItemId!.Value)).OfType<BaseItem>().ToArray();
        var photos = items.Where(i => i is Photo).ToArray();
        var parents = photos.Select(p => p.GetParent()).OfType<Folder>().Distinct().ToArray();
        _libraryManager.DeleteItemsUnsafeFast(photos);
        foreach (var parent in parents)
        {
            parent.Children = null;
            parent.UserData = null;
        }

        foreach (var item in items.Where(i => i is not Photo))
        {
            _libraryManager.DeleteItem(item, new DeleteOptions { DeleteFileLocation = false }, true);
        }
    }

    // Gives files that came back what users had done with them
    private async Task RestoreAsync(FileOperation operation)
    {
        var links = new List<(SavedLink Link, Guid ItemId)>();
        foreach (var group in operation.Entries.Where(e => e.State == FileEntryState.Done && (e.Source is not null || operation.Kind != FileOperationKind.PutBack)).GroupBy(e => e.Source is not null && operation.Kind == FileOperationKind.PutBack ? Guid.ParseExact(e.Source.Split('-')[0], "N") : operation.Id))
        {
            var saved = _journal.GetItems(group.Key);
            foreach (var entry in group)
            {
                var step = entry.Steps[0];
                var from = operation.Kind == FileOperationKind.PutBack
                    ? _journal.Get(group.Key)!.Entries[int.Parse(entry.Source!.Split('-')[1], System.Globalization.CultureInfo.InvariantCulture)].Steps[0].From
                    : step.From;
                foreach (var old in saved.Where(s => UploadOverlay.IsSameOrUnder(s.Path, from)))
                {
                    var path = step.To + old.Path[from.Length..];
                    if (_libraryManager.FindByPath(path, null) is not { } item)
                    {
                        continue;
                    }

                    foreach (var data in old.UserData)
                    {
                        if (_userManager.GetUserById(data.UserId) is { } user && _userDataManager.GetUserData(user, item) is { } current
                            && (current.IsFavorite != data.Data.IsFavorite || current.Played != data.Data.Played || current.PlaybackPositionTicks != data.Data.PlaybackPositionTicks || current.PlayCount != data.Data.PlayCount || current.Rating != data.Data.Rating))
                        {
                            data.Data.Key = current.Key;
                            _userDataManager.SaveUserData(user, item, data.Data, UserDataSaveReason.Import, CancellationToken.None);
                        }
                    }

                    // Otherwise it would be the newest thing in the library
                    if (old.Created is { } created && Math.Abs((item.DateCreated - created).TotalSeconds) > 1)
                    {
                        item.DateCreated = created;
                        await item.UpdateToRepositoryAsync(ItemUpdateType.MetadataEdit, CancellationToken.None).ConfigureAwait(false);
                    }

                    links.AddRange(old.Links.Select(l => (l, item.Id)));
                }
            }
        }

        foreach (var (link, itemId) in links.OrderBy(l => l.Link.Position))
        {
            try
            {
                // The list in memory can still have the entry, although the database has not
                if (_libraryManager.GetItemById(link.ParentId) is Folder list and (Playlist or BoxSet))
                {
                    list.LinkedChildren = list.LinkedChildren.Where(c => c.ItemId?.Equals(itemId) != true).ToArray();
                    await (list is Playlist playlist
                        ? _playlistManager.AddItemToPlaylistAsync(playlist.Id, [itemId], link.Position, playlist.OwnerUserId)
                        : _collectionManager.AddToCollectionAsync(list.Id, [itemId])).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Unable to add {Item} to {Playlist} again", itemId, link.ParentId);
            }
        }
    }

    private Task ListAsync(string path) => ListFolderAsync(path);

    // Finds the library folder of a path. If Jellyfin doesn't know it yet, the folders above it are read.
    private async Task<Folder?> ListFolderAsync(string path)
    {
        if (_libraryManager.FindByPath(path, true) is Folder known)
        {
            return known;
        }

        if (Path.GetDirectoryName(path) is not { } parentPath || !GetLocations(parentPath).Any() || await ListFolderAsync(parentPath).ConfigureAwait(false) is not { } parent)
        {
            return null;
        }

        await ValidateAsync(parent, false).ConfigureAwait(false);
        return _libraryManager.FindByPath(path, true) as Folder;
    }

    private async Task ValidateAsync(Folder folder, bool isRecursive)
    {
        try
        {
            if (Directory.Exists(folder.Path) || UploadOverlay.HasUploads(folder.Path))
            {
                await folder.ValidateChildren(new Progress<double>(), new MetadataRefreshOptions(new DirectoryService(_fileSystem)), isRecursive, false, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            // The next scan does the same
            _logger.LogWarning(ex, "Unable to read {Path} again", folder.Path);
        }
    }

    private void GatherMemories()
    {
        try
        {
            _memories.Gather(new Progress<double>(), CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Unable to update the memories");
        }
    }

    private Task LogActivityAsync(User user, FileOperation operation)
    {
        var done = operation.Entries.Where(e => e.State == FileEntryState.Done).ToArray();
        var what = done.Length == 1 ? Path.GetFileName(done[0].Steps[0] is { From.Length: > 0 } s ? s.From : done[0].Steps[0].To) : done.Length + " files and folders";
        var verb = operation.Kind switch
        {
            FileOperationKind.Delete => "deleted",
            FileOperationKind.PutBack => "put back",
            FileOperationKind.Erase => "erased for good",
            FileOperationKind.Rename => "renamed",
            FileOperationKind.Undo => "undid a change of",
            _ => "moved"
        };
        return done.Length == 0 ? Task.CompletedTask : _activityManager.CreateAsync(new ActivityLog(user.Username + " " + verb + " " + what, "FilesChanged", user.Id)
        {
            ShortOverview = GetPlace(GetPlacePath(done[0]))
        });
    }

    private Job FindJob(Guid userId, Guid id)
        => _jobs.TryGetValue(id, out var job) && job.UserId.Equals(userId) ? job : throw new FileException(StatusCodes.Status404NotFound, "Unknown", "This isn't running anymore");

    // One at a time, so that nothing moves away from under another job
    private async Task<FileJobDto> RunAsync(User user, bool waitForEnd, Func<Job, Task<FileOperation>> work)
    {
        foreach (var old in _jobs.Values.Where(j => j.Ended < DateTime.UtcNow.AddMinutes(-10)))
        {
            _jobs.TryRemove(old.Id, out _);
        }

        var job = new Job(user.Id);
        _jobs[job.Id] = job;
        var task = Task.Run(async () =>
        {
            await _lock.WaitAsync().ConfigureAwait(false);
            try
            {
                // A scan that is under way would not know about the change
                while (_libraryManager.IsScanRunning && !job.IsCanceled)
                {
                    await Task.Delay(500).ConfigureAwait(false);
                }

                if (job.IsCanceled)
                {
                    throw new FileException(StatusCodes.Status409Conflict, "Stopped", "Stopped before anything was done");
                }

                job.State = FileJobState.Running;
                job.Result = await work(job).ConfigureAwait(false);
            }
            catch (FileException ex)
            {
                job.Error = ex;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to change files");
                job.Error = new(StatusCodes.Status500InternalServerError, "Error", "Something went wrong. Look at the history to see what was done");
            }
            finally
            {
                job.Ended = DateTime.UtcNow;
                job.State = FileJobState.Finished;
                _lock.Release();
            }
        });

        await Task.WhenAny(task, waitForEnd ? task : Task.Delay(_quick)).ConfigureAwait(false);
        return job is { State: FileJobState.Finished, Error: { } error } ? throw error : ToDto(user, job);
    }

    private FileJobDto ToDto(User user, Job job)
        => new(job.Id, job.State, job.State == FileJobState.Finished ? 100 : job.Percent, job.Error?.Message, job is { State: FileJobState.Finished, Result: { } result } ? ToDto(user, result, GetLibraries(user)) : null);

    private FileOperationDto ToDto(User user, FileOperation operation, List<Folder> libraries)
    {
        var open = operation.Entries.Where(e => CanReverse(operation, e)).ToArray();
        return new(
            operation.Id,
            operation.Kind,
            operation.UserName,
            operation.Time,
            open.Length > 0 && open.All(e => IsReverseAllowed(user, operation, e, libraries)),
            operation.Entries.Any(e => e.IsUndone),
            operation.Entries.Count(e => e.State == FileEntryState.Done),
            operation.Entries.Count,
            operation.Entries.OrderBy(e => e.State != FileEntryState.Failed && e.Error is null).Take(50).Select(e => ToDto(operation, e)).ToArray());
    }

    private FileEntryDto ToDto(FileOperation operation, FileEntry entry)
    {
        var (from, to) = (entry.Steps[0].From, entry.Steps[0].To);
        if (from.Length > 0 && to.Length == 0 && !Path.IsPathRooted(from))
        {
            return new(from, false, string.Empty, null, null, null, entry.Error);
        }

        var name = Path.GetFileName(operation.Kind == FileOperationKind.PutBack || from.Length == 0 ? to : from);
        var newName = to.Length > 0 && Path.GetFileName(to) != name && operation.Kind != FileOperationKind.Delete ? Path.GetFileName(to) : null;
        return new(
            name,
            entry.IsFolder,
            from.Length == 0 || IsDeletedPath(from) ? string.Empty : GetPlace(from),
            to.Length == 0 || IsDeletedPath(to) ? null : GetPlace(to),
            newName,
            operation.Kind is FileOperationKind.Delete or FileOperationKind.Erase || to.Length == 0 ? null : _libraryManager.FindByPath(to, null)?.Id,
            entry.Error);
    }

    // Finds free places in Jellyfin Deleted, with the same folders as in the library
    private sealed class DeletedNames
    {
        private readonly FileService _service;
        private readonly HashSet<string> _taken;
        private readonly HashSet<string> _folders;

        public DeletedNames(FileService service)
        {
            _service = service;
            _taken = new(StringComparer.OrdinalIgnoreCase);
            _folders = service.GetDeletedEntries().Where(e => e.Entry.IsFolder).Select(e => GetDeletedPath(e.Operation, e.Entry.Steps[0])!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        public string Add(string path)
        {
            string[] parts;
            if (UploadOverlay.IsUpload(path))
            {
                parts = Path.GetRelativePath(Path.GetDirectoryName(UploadOverlay.Base!)!, path).Split(Path.DirectorySeparatorChar);
            }
            else
            {
                var location = _service.GetLocations(path).MinBy(l => l.Length) ?? Path.GetDirectoryName(path)!;
                parts = [Path.GetFileName(location), .. Path.GetRelativePath(location, path).Split(Path.DirectorySeparatorChar)];
            }

            var result = FileMover.GetDeletedFolder(path);
            parts = parts.Where(p => p.Length > 0).ToArray();
            for (var i = 0; i < parts.Length; i++)
            {
                // A folder that was deleted as a whole stays as it was, so what comes later goes next to it
                var isLast = i == parts.Length - 1;
                var isFolder = !isLast || Directory.Exists(path);
                var candidate = Path.Combine(result, parts[i]);
                for (var n = 2; _folders.Contains(candidate) || (isLast ? _taken.Contains(candidate) || FileMover.Exists(candidate) : File.Exists(candidate)); n++)
                {
                    candidate = Path.Combine(result, FileMover.GetNumberedName(parts[i], n, isFolder));
                }

                result = candidate;
            }

            _taken.Add(result);
            if (Directory.Exists(path))
            {
                _folders.Add(result);
            }

            return result;
        }
    }

#pragma warning disable CA1001 // Without a timer, there is nothing to dispose of
    private sealed class Job(Guid userId)
#pragma warning restore CA1001
    {
        private readonly CancellationTokenSource _cancellation = new();
        private volatile FileJobState _state;
        private volatile int _percent;

        public Guid Id { get; } = Guid.NewGuid();

        public Guid UserId { get; } = userId;

        public FileJobState State
        {
            get => _state;
            set => _state = value;
        }

        public int Percent
        {
            get => _percent;
            set => _percent = value;
        }

        public DateTime Ended { get; set; } = DateTime.MaxValue;

        public FileOperation? Result { get; set; }

        public FileException? Error { get; set; }

        public CancellationToken Token => _cancellation.Token;

        public bool IsCanceled
        {
            get => _cancellation.IsCancellationRequested;
            set => _cancellation.Cancel();
        }
    }
}
