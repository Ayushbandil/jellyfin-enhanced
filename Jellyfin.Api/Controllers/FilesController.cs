using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Threading.Tasks;
using Jellyfin.Api.Extensions;
using Jellyfin.Api.Files;
using Jellyfin.Api.Uploads;
using MediaBrowser.Common.Extensions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Jellyfin.Api.Controllers;

/// <summary>
/// Organizes the files in libraries. Every action needs a signed-in user with the permission for it, API keys can't do anything here.
/// </summary>
[Authorize]
public class FilesController : BaseJellyfinApiController, IActionFilter
{
    private readonly FileService _files;

    /// <summary>Initializes a new instance of the <see cref="FilesController"/> class.</summary>
    /// <param name="files">The file service.</param>
    public FilesController(FileService files)
    {
        _files = files;
    }

    /// <summary>Tells what would happen before something is deleted or moved.</summary>
    /// <param name="request">The files.</param>
    /// <response code="200">Answer returned.</response>
    /// <returns>The answer.</returns>
    [HttpPost("Check")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<FileCheckDto> CheckFiles([FromBody, Required] CheckFilesDto request)
        => _files.Check(User.GetUserId(), request);

    /// <summary>Moves files and folders to Jellyfin Deleted.</summary>
    /// <param name="request">The files.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Delete")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> DeleteFiles([FromBody, Required] DeleteFilesDto request)
        => await _files.DeleteAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Moves files and folders to another folder.</summary>
    /// <param name="request">The files and the folder.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Move")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> MoveFiles([FromBody, Required] MoveFilesDto request)
        => await _files.MoveAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Renames a file or folder.</summary>
    /// <param name="request">The new name.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Rename")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> RenameFile([FromBody, Required] RenameFileDto request)
        => await _files.RenameAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Makes a folder.</summary>
    /// <param name="request">Where, and its name.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Folder")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> CreateFolder([FromBody, Required] NewFolderDto request)
        => await _files.CreateFolderAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Moves uploads to the places in the library that they are meant for.</summary>
    /// <param name="request">The uploads.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("MoveUploads")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> MoveUploads([FromBody, Required] MoveUploadsDto request)
        => await _files.MoveUploadsAsync(User.GetUserId(), request).ConfigureAwait(false);

    /// <summary>Gets what is in Jellyfin Deleted.</summary>
    /// <response code="200">Files returned.</response>
    /// <returns>The files and folders.</returns>
    [HttpGet("Deleted")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<DeletedFilesDto> GetDeletedFiles()
        => _files.GetDeleted(User.GetUserId());

    /// <summary>Puts deleted files back where they were.</summary>
    /// <param name="request">The deleted files.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Deleted/PutBack")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> PutBackFiles([FromBody, Required] PutBackFilesDto request)
        => await _files.PutBackAsync(User.GetUserId(), request.Ids).ConfigureAwait(false);

    /// <summary>Erases deleted files for good.</summary>
    /// <param name="request">The files, with the password.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("Deleted/Erase")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> EraseFiles([FromBody, Required] EraseFilesDto request)
        => await _files.EraseAsync(User.GetUserId(), request, HttpContext.GetNormalizedRemoteIP().ToString()).ConfigureAwait(false);

    /// <summary>Gets what was done with files, the newest first.</summary>
    /// <response code="200">History returned.</response>
    /// <returns>The history.</returns>
    [HttpGet("History")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<IReadOnlyList<FileOperationDto>> GetFileHistory()
        => Ok(_files.GetHistory(User.GetUserId()));

    /// <summary>Undoes an operation.</summary>
    /// <param name="operationId">What to undo.</param>
    /// <response code="200">Started, and finished if it was quick.</response>
    /// <returns>The job.</returns>
    [HttpPost("History/{operationId}/Undo")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public async Task<ActionResult<FileJobDto>> UndoFileOperation([FromRoute, Required] Guid operationId)
        => await _files.UndoAsync(User.GetUserId(), operationId).ConfigureAwait(false);

    /// <summary>Gets how far a job is.</summary>
    /// <param name="jobId">The job.</param>
    /// <response code="200">Job returned.</response>
    /// <returns>How far it is.</returns>
    [HttpGet("Jobs/{jobId}")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult<FileJobDto> GetFileJob([FromRoute, Required] Guid jobId)
        => _files.GetJob(User.GetUserId(), jobId);

    /// <summary>Stops a job. What is done stays done and can be undone.</summary>
    /// <param name="jobId">The job.</param>
    /// <response code="204">The job stops.</response>
    /// <returns>Nothing.</returns>
    [HttpDelete("Jobs/{jobId}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public ActionResult CancelFileJob([FromRoute, Required] Guid jobId)
    {
        _files.CancelJob(User.GetUserId(), jobId);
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
        if (context.Exception is FileException ex)
        {
            context.Result = new ObjectResult(new UploadErrorDto(ex.Code, ex.Message)) { StatusCode = ex.Status };
            context.ExceptionHandled = true;
        }
    }
}
