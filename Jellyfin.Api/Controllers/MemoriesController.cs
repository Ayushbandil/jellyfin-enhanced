using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Jellyfin.Api.Extensions;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Common.Extensions;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Memories;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Looks back at photos and home videos of earlier years. Users only get what they can open.
/// </summary>
[Authorize]
public class MemoriesController : BaseJellyfinApiController
{
    private readonly IMemoryService _memories;
    private readonly IUserManager _userManager;
    private readonly ILibraryManager _libraryManager;
    private readonly IImageProcessor _imageProcessor;

    /// <summary>Initializes a new instance of the <see cref="MemoriesController"/> class.</summary>
    /// <param name="memories">The memories.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="imageProcessor">The image processor.</param>
    public MemoriesController(IMemoryService memories, IUserManager userManager, ILibraryManager libraryManager, IImageProcessor imageProcessor)
    {
        _memories = memories;
        _userManager = userManager;
        _libraryManager = libraryManager;
        _imageProcessor = imageProcessor;
    }

    /// <summary>Gets the memories of a day.</summary>
    /// <param name="date">The day, today if there is none.</param>
    /// <response code="200">Memories returned.</response>
    /// <returns>The memories.</returns>
    [HttpGet]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MemoriesDto> GetMemories([FromQuery] DateTime? date)
        => _memories.GetMemories(GetCurrentUser(), date ?? DateTime.Today);

    /// <summary>Gets the picture of a memory.</summary>
    /// <param name="itemId">The photo or video.</param>
    /// <response code="200">Picture returned.</response>
    /// <response code="404">There is no such picture for this user.</response>
    /// <returns>The picture.</returns>
    [HttpGet("Cover/{itemId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetMemoryCover([FromRoute, Required] Guid itemId)
    {
        var item = _libraryManager.GetItemById(itemId);
        if (item is null || !item.IsVisibleStandalone(GetCurrentUser()) || _memories.GetCoverOptions(item) is not { } options)
        {
            return NotFound();
        }

        var (path, mimeType, _) = await _imageProcessor.ProcessImage(options).ConfigureAwait(false);
        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(path, mimeType ?? "image/jpeg");
    }

    /// <summary>Gets what the user has hidden from memories.</summary>
    /// <response code="200">List returned.</response>
    /// <returns>The list.</returns>
    [HttpGet("Hidden")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<HiddenMemoryDto>> GetHiddenMemories()
        => Ok(_memories.GetHidden(GetCurrentUser()));

    /// <summary>Hides an event, a date, a place, a tradition or a photo from the memories of the user.</summary>
    /// <param name="hidden">What to hide.</param>
    /// <response code="204">Hidden.</response>
    /// <response code="404">There is no such thing for this user.</response>
    /// <returns>Nothing.</returns>
    [HttpPost("Hidden")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public ActionResult HideMemory([FromBody, Required] HiddenMemoryDto hidden)
        => _memories.Hide(GetCurrentUser(), hidden) ? NoContent() : NotFound();

    /// <summary>Shows something in memories again.</summary>
    /// <param name="type">The type.</param>
    /// <param name="key">The key.</param>
    /// <response code="204">Shown again.</response>
    /// <returns>Nothing.</returns>
    [HttpDelete("Hidden")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult UnhideMemory([FromQuery, Required] string type, [FromQuery, Required] string key)
    {
        _memories.Unhide(GetCurrentUser(), type, key);
        return NoContent();
    }

    /// <summary>Gets the guessing game.</summary>
    /// <response code="200">Round returned.</response>
    /// <returns>The round.</returns>
    [HttpGet("Game")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MemoryGameDto> GetMemoryGame()
        => _memories.GetGame(GetCurrentUser(), false);

    /// <summary>Goes on with another round, once the open one is done.</summary>
    /// <response code="200">Round returned.</response>
    /// <returns>The round.</returns>
    [HttpPost("Game")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<MemoryGameDto> StartMemoryGame()
        => _memories.GetGame(GetCurrentUser(), true);

    /// <summary>Gets the points of everyone who has played the game.</summary>
    /// <response code="200">Scores returned.</response>
    /// <returns>The scores, the most points first.</returns>
    [HttpGet("Scores")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<MemoryScoreDto>> GetMemoryScores()
        => Ok(_memories.GetScores(GetCurrentUser()));

    /// <summary>Answers a question. Only the first answer counts.</summary>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="guess">The guess.</param>
    /// <param name="key">The key of the question.</param>
    /// <response code="200">Round returned.</response>
    /// <response code="400">There is no such question or answer.</response>
    /// <returns>The round.</returns>
    [HttpPost("Game/{number}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<MemoryGameDto> GuessMemory([FromRoute, Required] int number, [FromBody, Required] MemoryGuessDto guess, [FromQuery] string? key = null)
        => _memories.Guess(GetCurrentUser(), number, guess, key) is { } game ? game : BadRequest();

    /// <summary>Helps with a question, for fewer points.</summary>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="help">The help.</param>
    /// <param name="key">The key of the question.</param>
    /// <response code="200">Round returned.</response>
    /// <response code="400">There is no such help.</response>
    /// <returns>The round.</returns>
    [HttpPost("Game/{number}/Help/{help}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public ActionResult<MemoryGameDto> HelpGuessMemory([FromRoute, Required] int number, [FromRoute, Required] MemoryHelpKind help, [FromQuery] string? key = null)
        => _memories.HelpGuess(GetCurrentUser(), number, help, key) is { } game ? game : BadRequest();

    /// <summary>Gets the photo of a question, without its name or date.</summary>
    /// <param name="number">The number of the question, from 0.</param>
    /// <param name="photo">The number of the photo in the question, from 0.</param>
    /// <param name="key">The key of the question.</param>
    /// <response code="200">Picture returned.</response>
    /// <response code="404">There is no such picture for this user.</response>
    /// <returns>The picture.</returns>
    [HttpGet("Game/{number}/Photo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult> GetMemoryGamePhoto([FromRoute, Required] int number, [FromQuery] int photo = 0, [FromQuery] string? key = null)
    {
        if (_memories.GetGamePhotoOptions(GetCurrentUser(), number, photo, key) is not { } options)
        {
            return NotFound();
        }

        var (path, mimeType, _) = await _imageProcessor.ProcessImage(options).ConfigureAwait(false);
        Response.Headers.CacheControl = "no-store";
        return File(await System.IO.File.ReadAllBytesAsync(path, HttpContext.RequestAborted).ConfigureAwait(false), mimeType ?? "image/jpeg");
    }

    private User GetCurrentUser()
        => _userManager.GetUserById(User.GetUserId()) ?? throw new ResourceNotFoundException();
}
