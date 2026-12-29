using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.IO;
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

    private readonly ILogger _logger;
    private readonly HashSet<string> _usedNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _visitedItems = [];
    private readonly List<(string EntryName, string FilePath)> _files = [];
    private readonly List<string> _skipped = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ZipDownloadHelper"/> class.
    /// </summary>
    /// <param name="logger">The logger.</param>
    public ZipDownloadHelper(ILogger logger)
    {
        _logger = logger;
        _usedNames.Add(SkippedListName);
    }

    /// <summary>
    /// Gets the files that will be added to the archive.
    /// </summary>
    public IReadOnlyList<(string EntryName, string FilePath)> Files => _files;

    /// <summary>
    /// Gets the names of the items that can't be downloaded.
    /// </summary>
    public IReadOnlyList<string> Skipped => _skipped;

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
        => AddItem(item, user, string.Empty);

    /// <summary>
    /// Adds a file.
    /// </summary>
    /// <param name="folder">The folder in the archive. Empty, or ending with a slash.</param>
    /// <param name="filePath">The path of the file on disk.</param>
    public void AddFile(string folder, string filePath)
        => _files.Add((GetUniqueName(folder, GetSafeName(Path.GetFileName(filePath))), filePath));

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

            if (skipped.Count > 0)
            {
                var entry = archive.CreateEntry(SkippedListName);
                var destination = await entry.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using (destination.ConfigureAwait(false))
                {
                    var text = "These items could not be downloaded:\r\n" + string.Join("\r\n", skipped) + "\r\n";
                    await destination.WriteAsync(Encoding.UTF8.GetBytes(text), cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }

    private void AddItem(BaseItem item, User user, string parentFolder)
    {
        // An item can be selected together with its folder, and collections can contain each other.
        if (!_visitedItems.Add(item.Id))
        {
            return;
        }

        if (item is Folder folder)
        {
            // Collections and playlists are folders in the Jellyfin data directory, their name is what the user knows.
            var name = item is BoxSet or Playlist || string.IsNullOrEmpty(item.Path)
                ? item.Name
                : Path.GetFileName(Path.TrimEndingDirectorySeparator(item.Path));
            var entryFolder = GetUniqueName(parentFolder, GetSafeName(name)) + "/";

            foreach (var child in folder.GetChildren(user, true).OrderBy(i => i.SortName, StringComparer.OrdinalIgnoreCase))
            {
                AddItem(child, user, entryFolder);
            }

            return;
        }

        if (item.CanDownload(user))
        {
            AddFile(parentFolder, ResolvePath(item.Path));

            if (item is Video video)
            {
                foreach (var part in video.GetAdditionalParts(user))
                {
                    AddItem(part, user, parentFolder);
                }
            }
        }
        else if (!item.IsVirtualItem)
        {
            _skipped.Add(parentFolder + GetSafeName(item.Name));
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
