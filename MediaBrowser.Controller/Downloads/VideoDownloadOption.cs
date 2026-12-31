namespace MediaBrowser.Controller.Downloads;

/// <summary>A size in which a video can be downloaded.</summary>
/// <param name="Id">The id, 'original' for the file as it is.</param>
/// <param name="Width">The width.</param>
/// <param name="Height">The height.</param>
/// <param name="FrameRate">The rounded frame rate, 0 if it is unknown.</param>
/// <param name="Size">The size in bytes, estimated for everything but the original.</param>
public record VideoDownloadOption(string Id, int Width, int Height, int FrameRate, long Size);
