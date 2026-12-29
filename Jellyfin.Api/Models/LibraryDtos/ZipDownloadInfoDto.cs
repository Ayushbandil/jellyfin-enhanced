namespace Jellyfin.Api.Models.LibraryDtos;

/// <summary>
/// Describes a zip download before it starts.
/// </summary>
public class ZipDownloadInfoDto
{
    /// <summary>
    /// Gets or sets the number of files that will be in the archive.
    /// </summary>
    public int FileCount { get; set; }

    /// <summary>
    /// Gets or sets the number of items that will be left out, because they can't be downloaded or their file is missing.
    /// </summary>
    public int SkippedCount { get; set; }

    /// <summary>
    /// Gets or sets the total size of the files in bytes.
    /// </summary>
    public long TotalSize { get; set; }
}
