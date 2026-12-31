using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using MediaBrowser.Controller.Library;
using Microsoft.AspNetCore.Http;

namespace Jellyfin.Api.Files;

/// <summary>
/// Moves files and folders on disk. It never overwrites anything, and it erases only what is in Jellyfin Deleted.
/// </summary>
public static class FileMover
{
    /// <summary>The folder for deleted files. Each drive has its own, so that deleting never copies.</summary>
    public const string DeletedName = "Jellyfin Deleted";

    private const string PartPrefix = ".jellyfin-part ";
    private const long SpareBytes = 1024L * 1024 * 1024;

    /// <summary>Gets the main folder of the drive that a path is on.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The drive.</returns>
    public static string GetDrive(string path)
        => OperatingSystem.IsWindows()
            ? Path.GetPathRoot(path)!
            : DriveInfo.GetDrives().Select(d => d.Name).Where(d => UploadOverlay.IsSameOrUnder(path, d)).MaxBy(d => d.Length) ?? "/";

    /// <summary>Gets the folder for deleted files on the drive of a path.</summary>
    /// <param name="path">The path.</param>
    /// <returns>The folder.</returns>
    public static string GetDeletedFolder(string path) => Path.Combine(GetDrive(path), DeletedName);

    /// <summary>Whether something is there.</summary>
    /// <param name="path">The path.</param>
    /// <returns>True for a file or folder.</returns>
    public static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    /// <summary>Counts files.</summary>
    /// <param name="path">A file or folder.</param>
    /// <returns>The number of files and their size.</returns>
    public static (int Files, long Bytes) Measure(string path)
    {
        if (!Directory.Exists(path))
        {
            var file = new FileInfo(path);
            return file.Exists ? (1, file.Length) : (0, 0);
        }

        var (files, bytes) = (0, 0L);
        foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            files++;
            bytes += file.Length;
        }

        return (files, bytes);
    }

    /// <summary>Gives a name a number, as Windows does.</summary>
    /// <param name="name">The name.</param>
    /// <param name="number">The number.</param>
    /// <param name="isFolder">Whether it is a folder, which has no extension.</param>
    /// <returns>The name with the number.</returns>
    public static string GetNumberedName(string name, int number, bool isFolder)
        => isFolder ? $"{name} ({number})" : $"{Path.GetFileNameWithoutExtension(name)} ({number}){Path.GetExtension(name)}";

    /// <summary>Moves a file or folder. If it goes to another drive, it is copied and compared, and then the original goes to Jellyfin Deleted.</summary>
    /// <param name="step">The paths.</param>
    /// <param name="progress">Gets the number of bytes that were copied.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    public static void Move(FileStep step, Action<long> progress, CancellationToken cancellationToken)
    {
        if (!Exists(step.From))
        {
            throw new FileException(StatusCodes.Status404NotFound, "Gone", "It isn't there anymore");
        }

        // Only the letter case can be different, then Windows finds the same file under the new name
        if (Exists(step.To) && !(OperatingSystem.IsWindows() && step.From.Equals(step.To, StringComparison.OrdinalIgnoreCase)))
        {
            throw new FileException(StatusCodes.Status409Conflict, "Exists", "The name is already taken");
        }

        try
        {
            CreateFolderFor(step.To);
            if (step.Original is null)
            {
                Rename(step.From, step.To);
                return;
            }

            var part = GetPartPath(step.To);
            try
            {
                Copy(step.From, part, progress, cancellationToken);
                Rename(part, step.To);
            }
            catch
            {
                Remove(part);
                throw;
            }

            CreateFolderFor(step.Original);
            Rename(step.From, step.Original);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileException(StatusCodes.Status423Locked, "InUse", GetReason(ex));
        }
    }

    /// <summary>Finds out what happened to a file that was being moved when the server stopped, and finishes it if the copy was complete.</summary>
    /// <param name="step">The paths.</param>
    /// <returns>True if it was moved, false if it is where it was, and null if its drive is missing.</returns>
    public static bool? Recover(FileStep step)
    {
        if (!Directory.Exists(GetDrive(step.From)) || !Directory.Exists(GetDrive(step.To)))
        {
            return null;
        }

        Remove(GetPartPath(step.To));
        if (!Exists(step.To))
        {
            return false;
        }

        if (step.Original is not null && Exists(step.From) && !Exists(step.Original))
        {
            CreateFolderFor(step.Original);
            Rename(step.From, step.Original);
        }

        return true;
    }

    /// <summary>Erases something in Jellyfin Deleted for good.</summary>
    /// <param name="path">The path.</param>
    public static void Erase(string path)
    {
        var root = GetDeletedFolder(path);
        path = Path.GetFullPath(path);
        if (!UploadOverlay.IsSameOrUnder(path, root) || path.Length <= root.Length + 1)
        {
            throw new InvalidOperationException("Only files in " + root + " can be erased");
        }

        try
        {
            if (Directory.Exists(path))
            {
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint }).Where(f => f.IsReadOnly))
                {
                    file.IsReadOnly = false;
                }

                Directory.Delete(path, true);
            }
            else if (File.Exists(path))
            {
                File.SetAttributes(path, FileAttributes.Normal);
                File.Delete(path);
            }

            RemoveEmptyFolders(Path.GetDirectoryName(path)!, root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new FileException(StatusCodes.Status423Locked, "InUse", GetReason(ex));
        }
    }

    /// <summary>Removes a folder and those above it as long as they are empty.</summary>
    /// <param name="folder">The folder.</param>
    /// <param name="root">The folder that stays.</param>
    public static void RemoveEmptyFolders(string folder, string root)
    {
        try
        {
            while (folder.Length > root.Length && UploadOverlay.IsSameOrUnder(folder, root) && Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
            {
                Directory.Delete(folder);
                folder = Path.GetDirectoryName(folder)!;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An empty folder does no harm
        }
    }

    /// <summary>Checks that files fit on the drive that they are copied to.</summary>
    /// <param name="folder">The folder that they go to.</param>
    /// <param name="bytes">Their size.</param>
    public static void CheckFreeSpace(string folder, long bytes)
    {
        if (new DriveInfo(GetDrive(folder)).AvailableFreeSpace < bytes + SpareBytes)
        {
            throw new FileException(StatusCodes.Status507InsufficientStorage, "DiskFull", "There isn't enough space on the other drive");
        }
    }

    private static string GetPartPath(string path) => Path.Combine(Path.GetDirectoryName(path)!, PartPrefix + Path.GetFileName(path));

    private static string GetReason(Exception ex)
        => ex is UnauthorizedAccessException ? "Windows doesn't allow it, or a file is open in another program"
            : (ex.HResult & 0xFFFF) is 112 or 28 ? "The drive is full"
            : "It is being used right now. Try again when nobody plays it";

    private static void CreateFolderFor(string path)
    {
        var folder = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(folder);

        // If the drive itself is a library, Jellyfin has to leave this folder out
        var root = GetDeletedFolder(path);
        if (UploadOverlay.IsSameOrUnder(path, root) && !File.Exists(Path.Combine(root, ".ignore")))
        {
            File.WriteAllText(Path.Combine(root, ".ignore"), string.Empty);
            if (OperatingSystem.IsWindows())
            {
                File.SetAttributes(Path.Combine(root, ".ignore"), FileAttributes.Hidden);
            }
        }
    }

    private static void Rename(string from, string to)
    {
        if (Directory.Exists(from))
        {
            Directory.Move(from, to);
        }
        else
        {
            File.Move(from, to, false);
        }
    }

    // Only for copies that this class made and didn't finish
    private static void Remove(string part)
    {
        if (Directory.Exists(part))
        {
            Directory.Delete(part, true);
        }
        else
        {
            File.Delete(part);
        }
    }

    private static void Copy(string from, string to, Action<long> progress, CancellationToken cancellationToken)
    {
        Remove(to);
        if (!Directory.Exists(from))
        {
            CopyFile(from, to, progress, cancellationToken);
            return;
        }

        var source = new DirectoryInfo(from);
        Directory.CreateDirectory(to);
        foreach (var info in source.EnumerateFileSystemInfos())
        {
            if (info.LinkTarget is not null)
            {
                throw new FileException(StatusCodes.Status409Conflict, "Link", "It has a link to another folder in it");
            }

            Copy(info.FullName, Path.Combine(to, info.Name), progress, cancellationToken);
        }

        Directory.SetCreationTimeUtc(to, source.CreationTimeUtc);
        Directory.SetLastWriteTimeUtc(to, source.LastWriteTimeUtc);
    }

    private static void CopyFile(string from, string to, Action<long> progress, CancellationToken cancellationToken)
    {
        var buffer = new byte[1024 * 1024];
        byte[] sourceHash;
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        using (var source = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read))
        using (var target = new FileStream(to, FileMode.CreateNew, FileAccess.Write))
        {
            int read;
            while ((read = source.Read(buffer)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                target.Write(buffer, 0, read);
                hash.AppendData(buffer, 0, read);
                progress(read);
            }

            target.Flush(true);
            sourceHash = hash.GetHashAndReset();
        }

        using (var copy = new FileStream(to, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!SHA256.HashData(copy).AsSpan().SequenceEqual(sourceHash))
            {
                throw new FileException(StatusCodes.Status500InternalServerError, "Damaged", "The copy isn't the same as the original, so the original stays where it is");
            }
        }

        var info = new FileInfo(from);
        File.SetCreationTimeUtc(to, info.CreationTimeUtc);
        File.SetLastWriteTimeUtc(to, info.LastWriteTimeUtc);
    }
}
