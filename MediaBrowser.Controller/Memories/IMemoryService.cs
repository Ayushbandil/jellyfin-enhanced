using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Memories;

/// <summary>Looks back at the photos and home videos of earlier years. It only reads the libraries.</summary>
public interface IMemoryService
{
    /// <summary>Collects the date and the event of every photo and home video.</summary>
    /// <param name="progress">The progress.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    void Gather(IProgress<double> progress, CancellationToken cancellationToken);

    /// <summary>Chooses the memories of the next days for every user, and makes their covers.</summary>
    /// <param name="progress">The progress.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task.</returns>
    Task PrepareAsync(IProgress<double> progress, CancellationToken cancellationToken);

    /// <summary>Gets how the cover of a memory is made. Prepared covers are only found again with the same options.</summary>
    /// <param name="item">The photo or video.</param>
    /// <returns>The options, or null if there is no picture.</returns>
    ImageProcessingOptions? GetCoverOptions(BaseItem item);

    /// <summary>Removes what is no longer needed. Files on a drive that is not connected still count as there.</summary>
    /// <param name="cancellationToken">The cancellation token.</param>
    void CleanUp(CancellationToken cancellationToken);

    /// <summary>Remembers the new IDs of files that were moved.</summary>
    /// <param name="ids">The old IDs with the new ones.</param>
    void Move(IReadOnlyDictionary<Guid, Guid> ids);

    /// <summary>Gets the memories of a day. Only what the user can open right now is in them.</summary>
    /// <param name="user">The user.</param>
    /// <param name="date">The day.</param>
    /// <returns>The memories.</returns>
    MemoriesDto GetMemories(User user, DateTime date);

    /// <summary>Gets what a user has hidden.</summary>
    /// <param name="user">The user.</param>
    /// <returns>The list.</returns>
    IReadOnlyList<HiddenMemoryDto> GetHidden(User user);

    /// <summary>Hides something from the memories of a user.</summary>
    /// <param name="user">The user.</param>
    /// <param name="hidden">What to hide.</param>
    /// <returns>False if there is no such thing for this user.</returns>
    bool Hide(User user, HiddenMemoryDto hidden);

    /// <summary>Shows something again.</summary>
    /// <param name="user">The user.</param>
    /// <param name="type">The type.</param>
    /// <param name="key">The key.</param>
    void Unhide(User user, string type, string key);

    /// <summary>Gets the guessing game.</summary>
    /// <param name="user">The user.</param>
    /// <param name="isNew">Whether to go on with another round. It only starts once the open one is done.</param>
    /// <returns>The round.</returns>
    MemoryGameDto GetGame(User user, bool isNew);

    /// <summary>Gets the points of everyone who has played, the most first. They say nothing about photos.</summary>
    /// <param name="user">The user.</param>
    /// <returns>The scores. The user is always in it.</returns>
    IReadOnlyList<MemoryScoreDto> GetScores(User user);

    /// <summary>Answers a question. Only the first answer counts.</summary>
    /// <param name="user">The user.</param>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="guess">The guess.</param>
    /// <param name="key">The key of the question, or null if the page did not send it.</param>
    /// <returns>The round, or null if there is no such question or the guess makes no sense.</returns>
    MemoryGameDto? Guess(User user, int number, MemoryGuessDto guess, string? key);

    /// <summary>Helps with a question, for fewer points.</summary>
    /// <param name="user">The user.</param>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="help">The help.</param>
    /// <param name="key">The key of the question, or null if the page did not send it.</param>
    /// <returns>The round, or null if there is no such help.</returns>
    MemoryGameDto? HelpGuess(User user, int number, MemoryHelpKind help, string? key);

    /// <summary>Gets how the photo of a question is made.</summary>
    /// <param name="user">The user.</param>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="photo">The number of the photo in the question, from 0.</param>
    /// <param name="key">The key of the question, or null if the page did not send it.</param>
    /// <returns>The options, or null if there is no such photo for this user.</returns>
    ImageProcessingOptions? GetGamePhotoOptions(User user, int number, int photo, string? key);
}
