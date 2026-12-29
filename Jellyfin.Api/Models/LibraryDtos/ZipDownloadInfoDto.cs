namespace Jellyfin.Api.Models.LibraryDtos;

/// <summary>
/// Describes a zip download before it starts.
/// </summary>
public class ZipDownloadInfoDto
{
    /// <summary>
    /// Gets or sets the number of files.
    /// </summary>
    public int FileCount { get; set; }

    /// <summary>
    /// Gets or sets the number of items that can't be downloaded.
    /// </summary>
    public int SkippedCount { get; set; }

    /// <summary>
    /// Gets or sets the total size of the files in bytes.
    /// </summary>
    public long TotalSize { get; set; }
}
