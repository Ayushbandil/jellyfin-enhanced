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

    private User GetCurrentUser()
        => _userManager.GetUserById(User.GetUserId()) ?? throw new ResourceNotFoundException();
}
