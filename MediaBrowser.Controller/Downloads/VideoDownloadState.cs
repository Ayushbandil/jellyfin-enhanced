namespace MediaBrowser.Controller.Downloads;

/// <summary>The state of a video that is converted for a download.</summary>
public enum VideoDownloadState
{
    /// <summary>Waits for another conversion.</summary>
    Queued,

    /// <summary>Is being converted.</summary>
    Converting,

    /// <summary>The file can be downloaded.</summary>
    Ready,

    /// <summary>The conversion failed.</summary>
    Failed,

    /// <summary>The server does not have enough free space for the file.</summary>
    NoSpace
}
