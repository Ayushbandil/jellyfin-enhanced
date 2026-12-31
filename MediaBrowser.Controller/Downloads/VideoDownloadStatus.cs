namespace MediaBrowser.Controller.Downloads;

/// <summary>The progress of a conversion.</summary>
/// <param name="State">The state.</param>
/// <param name="Progress">The progress in percent.</param>
/// <param name="Size">The size of the finished file in bytes, 0 before.</param>
public record VideoDownloadStatus(VideoDownloadState State, double Progress, long Size);
