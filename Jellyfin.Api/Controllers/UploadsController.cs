using System;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Uploads;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Uploads photos and videos. They wait in the uploads folder until someone moves them into the library.
/// </summary>
[Authorize]
public class UploadsController : BaseJellyfinApiController, IActionFilter
{
    private readonly UploadService _uploads;

    /// <summary>Initializes a new instance of the <see cref="UploadsController"/> class.</summary>
    /// <param name="uploads">The upload service.</param>
    public UploadsController(UploadService uploads)
    {
        _uploads = uploads;
    }

    /// <summary>Gets whether and what the user can upload into a folder.</summary>
    /// <param name="folderId">The library folder.</param>
    /// <response code="200">Information returned.</response>
    /// <returns>The information.</returns>
    [HttpGet("Folder/{folderId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<UploadFolderDto> GetUploadFolder([FromRoute, Required] Guid folderId)
        => _uploads.GetFolderInfo(User.GetUserId(), folderId);

    /// <summary>Gets the uploads that wait to be moved into the library. Administrators get those of all users.</summary>
    /// <response code="200">Uploads returned.</response>
    /// <returns>The uploads.</returns>
    [HttpGet("Waiting")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<WaitingUploadsDto> GetWaitingUploads()
        => _uploads.GetWaiting(User.GetUserId());

    /// <summary>Lists finished uploads in the library right away.</summary>
    /// <param name="folderId">The library folder.</param>
    /// <response code="204">The folder is up to date.</response>
    /// <returns>Nothing.</returns>
    [HttpPost("Folder/{folderId}/Show")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<ActionResult> ShowUploads([FromRoute, Required] Guid folderId)
    {
        await _uploads.ShowAsync(User.GetUserId(), folderId).ConfigureAwait(false);
        return NoContent();
    }

    /// <summary>Starts an upload, or continues an unfinished one of the same file.</summary>
    /// <param name="request">The file.</param>
    /// <response code="200">Ready for data.</response>
    /// <returns>The state of the upload.</returns>
    [HttpPost]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<UploadStateDto>> StartUpload([FromBody, Required] StartUploadDto request)
        => await _uploads.StartAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Gets how much of an upload has arrived.</summary>
    /// <param name="uploadId">The upload.</param>
    /// <response code="200">State returned.</response>
    /// <returns>The state of the upload.</returns>
    [HttpGet("{uploadId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<UploadStateDto> GetUpload([FromRoute, Required] Guid uploadId)
        => _uploads.GetState(User.GetUserId(), uploadId);

    /// <summary>Adds a piece to an upload. The last piece finishes it.</summary>
    /// <param name="uploadId">The upload.</param>
    /// <param name="offset">Where the piece starts.</param>
    /// <response code="200">Piece stored.</response>
    /// <returns>The state of the upload.</returns>
    [HttpPatch("{uploadId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<UploadStateDto>> AppendUpload([FromRoute, Required] Guid uploadId, [FromQuery, Required] long offset)
        => await _uploads.AppendAsync(User.GetUserId(), uploadId, offset, Request.Body, HttpContext.RequestAborted).ConfigureAwait(false);

    /// <summary>Cancels an unfinished upload.</summary>
    /// <param name="uploadId">The upload.</param>
    /// <response code="204">Upload removed.</response>
    /// <returns>Nothing.</returns>
    [HttpDelete("{uploadId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult CancelUpload([FromRoute, Required] Guid uploadId)
    {
        _uploads.Cancel(User.GetUserId(), uploadId);
        return NoContent();
    }

    /// <inheritdoc />
    [NonAction]
    public void OnActionExecuting(ActionExecutingContext context)
    {
    }

    /// <inheritdoc />
    [NonAction]
    public void OnActionExecuted(ActionExecutedContext context)
    {
        if (context.Exception is UploadException ex)
        {
            context.Result = new ObjectResult(new UploadErrorDto(ex.Code, ex.Message)) { StatusCode = ex.Status };
            context.ExceptionHandled = true;
        }
    }
}
