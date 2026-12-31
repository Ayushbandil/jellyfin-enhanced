using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Downloads;

/// <summary>Converts videos to smaller files that can be downloaded, and keeps them for a day.</summary>
public interface IVideoDownloadService
{
    /// <summary>Gets the sizes in which a video can be downloaded, the original first.</summary>
    /// <param name="video">The video.</param>
    /// <returns>The sizes. Only the original if there is nothing smaller to offer.</returns>
    IReadOnlyList<VideoDownloadOption> GetOptions(Video video);

    /// <summary>Starts a conversion, or joins the one that is there already.</summary>
    /// <param name="video">The video.</param>
    /// <param name="optionId">The id of the size.</param>
    /// <param name="userId">The user who wants it.</param>
    /// <returns>The status, or null if the user has too many unfinished conversions.</returns>
    VideoDownloadStatus? Start(Video video, string optionId, Guid userId);

    /// <summary>Gets the status of a conversion. Conversions that nobody asks about are given up after a while.</summary>
    /// <param name="video">The video.</param>
    /// <param name="optionId">The id of the size.</param>
    /// <returns>The status, or null if there is no such conversion.</returns>
    VideoDownloadStatus? GetStatus(Video video, string optionId);

    /// <summary>Stops a conversion unless another user waits for it as well.</summary>
    /// <param name="video">The video.</param>
    /// <param name="optionId">The id of the size.</param>
    /// <param name="userId">The user who does not want it any more.</param>
    void Cancel(Video video, string optionId, Guid userId);

    /// <summary>Gets the finished file.</summary>
    /// <param name="video">The video.</param>
    /// <param name="optionId">The id of the size.</param>
    /// <returns>The path, or null if it is not there.</returns>
    string? GetFile(Video video, string optionId);
}
