#pragma warning disable SA1402, SA1649 // The small models are easier to read together
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Api.Uploads;

/// <summary>A request to upload one file.</summary>
/// <param name="FolderId">The library folder.</param>
/// <param name="Name">The file name, with subfolders separated by slashes when a folder is uploaded.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="LastModified">When the file was changed, in milliseconds since 1970. It recognizes a file that is picked again.</param>
public record StartUploadDto([Required] Guid FolderId, [Required] string Name, [Required] long Size, long LastModified);

/// <summary>The state of an upload.</summary>
/// <param name="Id">The upload.</param>
/// <param name="Offset">How many bytes have arrived.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="StoredName">The name that the finished file got.</param>
public record UploadStateDto(Guid Id, long Offset, long Size, string? StoredName = null);

/// <summary>Why something was refused.</summary>
/// <param name="Code">The reason, for programs.</param>
/// <param name="Message">The reason, for people.</param>
public record UploadErrorDto(string Code, string Message);

/// <summary>Whether and what a user can upload into a folder.</summary>
/// <param name="CanUpload">Whether the user can upload here.</param>
/// <param name="UsedBytes">The size of the user's waiting and unfinished uploads.</param>
/// <param name="LimitBytes">The user's limit.</param>
/// <param name="MaxFileBytes">The size limit of one file.</param>
/// <param name="ChunkBytes">How much to send at once.</param>
/// <param name="Extensions">The accepted file extensions.</param>
public record UploadFolderDto(bool CanUpload, long UsedBytes, long LimitBytes, long MaxFileBytes, int ChunkBytes, IReadOnlyCollection<string> Extensions);

/// <summary>What is known about an unfinished upload. It is stored next to its data.</summary>
/// <param name="Id">The upload.</param>
/// <param name="UserId">The uploader.</param>
/// <param name="FolderId">The library folder.</param>
/// <param name="Name">The name with subfolders.</param>
/// <param name="Size">The size in bytes.</param>
/// <param name="LastModified">When the file was changed.</param>
public record PendingUpload(Guid Id, Guid UserId, Guid FolderId, string Name, long Size, long LastModified);
