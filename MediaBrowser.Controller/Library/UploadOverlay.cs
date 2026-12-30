using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MediaBrowser.Model.IO;

namespace MediaBrowser.Controller.Library;

/// <summary>
/// Shows files that wait in the uploads folder as if they were in the library folder they are meant for.
/// Layout: {uploads}/{user}/{name of the outermost library folder}/{same subfolders as the real place}.
/// The files are moved into the library by hand. Nothing here writes to the library or renames an upload.
/// </summary>
public static class UploadOverlay
{
    /// <summary>The hidden file that proves that the uploads folder is really there.</summary>
    public const string MarkerName = ".jellyfin-uploads";

    /// <summary>The hidden folder for unfinished uploads.</summary>
    public const string StagingName = ".unfinished";

    private static readonly object _lock = new();
    private static State _state = new();
    private static string _statePath = string.Empty;

    /// <summary>Gets the uploads folder, or null if uploads are off.</summary>
    public static string? Base { get; private set; }

    /// <summary>Gets a value indicating whether the uploads folder is really there.</summary>
    public static bool IsAvailable => Base is not null && File.Exists(MarkerPath);

    /// <summary>Gets the folder for unfinished uploads.</summary>
    public static string StagingPath => Path.Combine(Base!, StagingName);

    private static string MarkerPath => Path.Combine(Base!, MarkerName);

    /// <summary>Turns uploads on or off.</summary>
    /// <param name="uploadsPath">The uploads folder, or nothing to turn uploads off.</param>
    /// <param name="statePath">The file that remembers what the folders in uploads stand for.</param>
    public static void Configure(string? uploadsPath, string statePath)
    {
        lock (_lock)
        {
            _statePath = statePath;
            _state = new();
            Base = null;

            if (File.Exists(statePath))
            {
                var state = JsonSerializer.Deserialize<State>(File.ReadAllText(statePath)) ?? new();
                state.Roots = new(state.Roots, StringComparer.OrdinalIgnoreCase);
                _state = state;
            }

            if (string.IsNullOrWhiteSpace(uploadsPath))
            {
                return;
            }

            Base = Path.TrimEndingDirectorySeparator(Path.GetFullPath(uploadsPath));
            if (File.Exists(MarkerPath))
            {
                return;
            }

            // Create it the first time. Later, a missing or strange folder can mean a missing drive, so leave that alone.
            var isNew = _state.Roots.Count == 0;
            var isKnown = Directory.Exists(Base) && _state.Users.Values.Any(u => _state.Roots.Keys.Any(r => Directory.Exists(Path.Combine(Base, u, r))));
            if (isNew || isKnown)
            {
                Directory.CreateDirectory(Base);
                File.WriteAllText(MarkerPath, "Jellyfin uses this file to see that the uploads folder is available. Please leave it here.");
                if (OperatingSystem.IsWindows())
                {
                    File.SetAttributes(MarkerPath, FileAttributes.Hidden);
                }
            }
        }
    }

    /// <summary>Gets where the uploads of a user for a library folder go.</summary>
    /// <param name="libraryFolder">The library folder.</param>
    /// <param name="libraryLocations">The folders of all libraries.</param>
    /// <param name="userId">The user.</param>
    /// <param name="userName">The user's name, for the folder of a new uploader.</param>
    /// <returns>The folder in uploads. It is not created.</returns>
    public static string GetUploadFolder(string libraryFolder, IEnumerable<string> libraryLocations, Guid userId, string userName)
    {
        lock (_lock)
        {
            if (!IsAvailable)
            {
                throw new UploadsUnavailableException();
            }

            libraryFolder = Path.TrimEndingDirectorySeparator(libraryFolder);
            var root = _state.Roots.FirstOrDefault(r => IsSameOrUnder(libraryFolder, r.Value));
            if (root.Key is null)
            {
                var path = libraryLocations.Select(Path.TrimEndingDirectorySeparator).Where(l => IsSameOrUnder(libraryFolder, l)).MinBy(l => l.Length)
                    ?? throw new ArgumentException("Not a library folder");
                root = new(FreeRootName(path), path);
                _state.Roots[root.Key] = root.Value;
                Save();
            }

            if (!_state.Users.TryGetValue(userId, out var user))
            {
                var wanted = CleanName(userName);
                user = wanted;
                for (var i = 2; _state.Users.Values.Contains(user, StringComparer.OrdinalIgnoreCase) || Directory.Exists(Path.Combine(Base!, user)); i++)
                {
                    user = wanted + " " + i;
                }

                _state.Users[userId] = user;
                Save();
            }

            return Path.Combine(Base!, user, root.Key, Path.GetRelativePath(root.Value, libraryFolder)).TrimEnd('.').TrimEnd(Path.DirectorySeparatorChar);
        }
    }

    /// <summary>Gets the folder of a user in uploads.</summary>
    /// <param name="userId">The user.</param>
    /// <returns>The folder, or null if the user never uploaded.</returns>
    public static string? GetUserFolder(Guid userId)
    {
        lock (_lock)
        {
            return Base is not null && _state.Users.TryGetValue(userId, out var user) ? Path.Combine(Base, user) : null;
        }
    }

    /// <summary>Checks if a path is the folder of a user in uploads, or a folder directly in it that stands for a library folder.</summary>
    /// <param name="path">The path.</param>
    /// <returns><c>true</c> if it is.</returns>
    public static bool IsTopFolder(string path)
        => IsUpload(path) && path[(Base!.Length + 1)..].Count(c => c == Path.DirectorySeparatorChar) < 2;

    /// <summary>Maps a path in the uploads folder to the library path it stands for. Other paths are returned unchanged.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The library path.</returns>
    public static string ToLibraryPath(string path)
    {
        if (!IsUpload(path))
        {
            return path;
        }

        var parts = path[(Base!.Length + 1)..].Split(Path.DirectorySeparatorChar, 3);
        lock (_lock)
        {
            return parts.Length < 2 || !_state.Roots.TryGetValue(parts[1], out var root) ? path
                : parts.Length == 2 ? root : Path.Combine(root, parts[2]);
        }
    }

    /// <summary>
    /// Gets the path that decides the ID of an item. An upload has the ID it will have in the library, so favorites stay when it is moved.
    /// If the library already has a file with that name, that file has the ID, and the upload gets its own until one of them is gone.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <returns>The path to use for the ID.</returns>
    public static string ToIdPath(string path)
    {
        var libraryPath = ToLibraryPath(path);
        return libraryPath != path && File.Exists(libraryPath) ? path : libraryPath;
    }

    /// <summary>Whether a path is in the uploads folder.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True for a file in the uploads folder.</returns>
    public static bool IsUpload(string? path) => Base is not null && path is not null && path.Length > Base.Length && IsSameOrUnder(path, Base);

    /// <summary>Gets the name of the uploader of a waiting upload.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The name of the user's folder.</returns>
    public static string? GetUploader(string? path) => IsUpload(path) ? path![(Base!.Length + 1)..].Split(Path.DirectorySeparatorChar, 2)[0] : null;

    /// <summary>Whether a user uploaded a file that still waits.</summary>
    /// <param name="path">The path.</param>
    /// <param name="userId">The user.</param>
    /// <returns>True for the user's own upload.</returns>
    public static bool IsUploadOf(string? path, Guid userId) => IsUpload(path) && GetUserFolder(userId) is { } folder && IsSameOrUnder(path!, folder);

    /// <summary>Gets the folders in uploads that stand for a library folder.</summary>
    /// <param name="libraryPath">The library folder.</param>
    /// <returns>Those that exist.</returns>
    public static IReadOnlyList<string> GetMirrors(string libraryPath)
    {
        if (Base is null)
        {
            return [];
        }

        libraryPath = Path.TrimEndingDirectorySeparator(libraryPath);
        KeyValuePair<string, string>[] roots;
        lock (_lock)
        {
            roots = _state.Roots.Where(r => IsSameOrUnder(libraryPath, r.Value)).ToArray();
        }

        if (roots.Length == 0)
        {
            return [];
        }

        if (!IsAvailable)
        {
            // Must not look like an empty folder: that would remove every upload from the library.
            throw new UploadsUnavailableException();
        }

        var users = Directory.EnumerateDirectories(Base).Where(d => !Path.GetFileName(d).StartsWith('.')).Order(StringComparer.Ordinal).ToArray();
        return roots
            .SelectMany(r => users.Select(u => r.Value.Length == libraryPath.Length
                ? Path.Combine(u, r.Key)
                : Path.Combine(u, r.Key, Path.GetRelativePath(r.Value, libraryPath))))
            .Where(Directory.Exists)
            .ToArray();
    }

    /// <summary>Whether uploads wait for a folder or anything below it.</summary>
    /// <param name="libraryPath">The library folder.</param>
    /// <returns>True if there are any.</returns>
    public static bool HasUploads(string libraryPath) => GetMirrors(libraryPath).Any(HasFiles);

    /// <summary>Gets the files that wait to be moved into the library.</summary>
    /// <param name="uploader">The folder of one user in uploads, or null for all users.</param>
    /// <returns>The files.</returns>
    public static IEnumerable<FileInfo> GetWaitingFiles(string? uploader = null)
    {
        if (Base is null)
        {
            return [];
        }

        if (!IsAvailable)
        {
            throw new UploadsUnavailableException();
        }

        return new DirectoryInfo(uploader ?? Base).EnumerateDirectories().Where(IsShown).SelectMany(GetFiles);

        static IEnumerable<FileInfo> GetFiles(DirectoryInfo folder)
            => folder.EnumerateFileSystemInfos().Where(IsShown).SelectMany(i => i is DirectoryInfo d ? GetFiles(d) : [(FileInfo)i]);
    }

    /// <summary>Adds waiting uploads to the listing of a library folder.</summary>
    /// <param name="path">The folder that is listed.</param>
    /// <param name="entries">What is really in it.</param>
    /// <param name="fileSystem">The file system.</param>
    /// <returns>The merged listing.</returns>
    public static FileSystemMetadata[] Merge(string path, FileSystemMetadata[] entries, IFileSystem fileSystem)
    {
        if (Base is null || IsUpload(path))
        {
            return entries;
        }

        try
        {
            var mirrors = GetMirrors(path);
            if (mirrors.Count == 0)
            {
                return entries;
            }

            var merged = entries.ToList();
            var names = entries.GroupBy(e => e.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var info in mirrors.SelectMany(m => new DirectoryInfo(m).EnumerateFileSystemInfos()))
            {
                if (!IsShown(info))
                {
                    continue;
                }

                var isTaken = names.TryGetValue(info.Name, out var existing);
                if (info is DirectoryInfo)
                {
                    if (isTaken || !HasFiles(info.FullName))
                    {
                        continue;
                    }
                }
                else if (isTaken && !existing!.IsDirectory && IsProbablySame(existing.FullName, info.FullName))
                {
                    // It is being moved into the library
                    continue;
                }

                var entry = fileSystem.GetFileSystemInfo(info.FullName);
                if (entry.IsDirectory)
                {
                    // A folder is always known by its library path, even when it only exists in uploads
                    entry.FullName = Path.Combine(path, info.Name);
                }

                names.TryAdd(info.Name, entry);
                merged.Add(entry);
            }

            if (!IsAvailable)
            {
                // It went away while we were reading, so what we have may be incomplete
                throw new UploadsUnavailableException();
            }

            return merged.ToArray();
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or (IOException and not UploadsUnavailableException))
        {
            throw new UploadsUnavailableException(ex);
        }
    }

    /// <summary>
    /// Whether a folder already has a file. A phone can call every photo "image.jpg", so this also finds a file that got a number from <see cref="GetFreeName"/>.
    /// </summary>
    /// <param name="folder">The folder.</param>
    /// <param name="name">The name.</param>
    /// <param name="size">The size.</param>
    /// <param name="lastModified">The time of the last change in milliseconds since 1970, or 0. Uploads keep it.</param>
    /// <returns>True if it does.</returns>
    public static bool HasSameFile(string folder, string name, long size, long lastModified)
    {
        var existing = new FileInfo(Path.Combine(folder, name));
        for (var i = 1; existing.Exists; i++)
        {
            // Another photo can have the same size, so a file with a number must have the same time as well
            if (existing.Length == size
                && (i == 1 || (lastModified > 0 && Math.Abs((existing.LastWriteTimeUtc - DateTimeOffset.FromUnixTimeMilliseconds(lastModified).UtcDateTime).TotalSeconds) < 2)))
            {
                return true;
            }

            existing = new FileInfo(Path.Combine(folder, GetNumberedName(name, i)));
        }

        return false;
    }

    private static string GetNumberedName(string name, int number)
        => Path.GetFileNameWithoutExtension(name) + " (" + number + ")" + Path.GetExtension(name);

    /// <summary>Finds a name that is free in a library folder and in all uploads for it.</summary>
    /// <param name="libraryFolder">The library folder.</param>
    /// <param name="name">The wanted name.</param>
    /// <returns>The free name.</returns>
    public static string GetFreeName(string libraryFolder, string name)
    {
        var taken = GetMirrors(libraryFolder).Append(libraryFolder).Where(Directory.Exists)
            .SelectMany(Directory.EnumerateFileSystemEntries)
            .Select(e => Path.GetFileName(e)!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candidate = name;
        for (var i = 1; taken.Contains(candidate); i++)
        {
            candidate = GetNumberedName(name, i);
        }

        return candidate;
    }

    /// <summary>Whether a path is a folder or in it.</summary>
    /// <param name="path">The path.</param>
    /// <param name="folder">The folder, without a separator at the end.</param>
    /// <returns>True if it is.</returns>
    public static bool IsSameOrUnder(string path, string folder)
        => path.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && (path.Length == folder.Length || path[folder.Length] == Path.DirectorySeparatorChar || Path.EndsInDirectorySeparator(folder));

    private static bool IsShown(FileSystemInfo info)
        => !info.Name.StartsWith('.')
            && info.LinkTarget is null
            && !info.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)
            && !info.Name.Equals("Thumbs.db", StringComparison.OrdinalIgnoreCase);

    // Moving files out by hand leaves empty folders behind
    private static bool HasFiles(string folder)
        => new DirectoryInfo(folder).EnumerateFileSystemInfos().Where(IsShown).Any(i => i is FileInfo || HasFiles(i.FullName));

    private static bool IsProbablySame(string libraryFile, string upload)
    {
        const int Sample = 65536;
        try
        {
            using var a = new FileStream(libraryFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var b = new FileStream(upload, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (a.Length > b.Length)
            {
                return false;
            }

            var bufferA = new byte[Sample];
            var bufferB = new byte[Sample];
            foreach (var position in new[] { 0, a.Length / 2, Math.Max(0, a.Length - Sample) })
            {
                a.Position = b.Position = position;
                var partA = bufferA.AsSpan(0, a.ReadAtLeast(bufferA, Sample, false));
                b.ReadAtLeast(bufferB, Sample, false);

                // A copy that is not finished is shorter, or has the full size already and is empty where nothing was written yet
                if (!partA.SequenceEqual(bufferB.AsSpan(0, partA.Length)) && partA.ContainsAnyExcept((byte)0))
                {
                    return false;
                }
            }

            return true;
        }
        catch (IOException)
        {
            // Windows locks a file while it is copied
            return true;
        }
    }

    private static string FreeRootName(string path)
    {
        var name = Path.GetFileName(path);
        var drive = Path.GetPathRoot(path)?.TrimEnd('\\', '/', ':') ?? string.Empty;
        name = CleanName(name.Length == 0 ? "Drive " + drive : name);
        var candidate = name;
        if (_state.Roots.ContainsKey(candidate) && drive.Length == 1)
        {
            candidate = $"{name} ({drive})";
        }

        for (var i = 2; _state.Roots.ContainsKey(candidate); i++)
        {
            candidate = $"{name} ({i})";
        }

        return candidate;
    }

    private static string CleanName(string name)
    {
        name = string.Concat(name.Select(c => c < ' ' || "<>:\"/\\|?*".Contains(c, StringComparison.Ordinal) ? '_' : c)).TrimEnd('.', ' ').TrimStart('.', ' ');
        return name.Length == 0 || IsReservedName(name) ? "_" + name : name;
    }

    /// <summary>Whether Windows reserves a file name for a device.</summary>
    /// <param name="name">The name.</param>
    /// <returns>True for names such as CON and COM1.txt.</returns>
    public static bool IsReservedName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"
            || (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) && "0123456789¹²³".Contains(stem[3], StringComparison.Ordinal));
    }

    private static void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_statePath)!);
        var temp = _statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_state));
        File.Move(temp, _statePath, true);
    }

    private sealed class State
    {
        /// <summary>Gets or sets the folder name in uploads and the library folder it stands for.</summary>
        public Dictionary<string, string> Roots { get; set; } = [];

        /// <summary>Gets or sets the folder name of each uploader. It stays the same when the user is renamed.</summary>
        public Dictionary<Guid, string> Users { get; set; } = [];
    }
}
