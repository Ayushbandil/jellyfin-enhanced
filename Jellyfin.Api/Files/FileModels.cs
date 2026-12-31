#pragma warning disable SA1201, SA1402, SA1649 // The small models are easier to read together
using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;

namespace Jellyfin.Api.Files;

/// <summary>What to check before something happens.</summary>
/// <param name="ItemIds">The files and folders.</param>
/// <param name="DestinationId">The folder to move them to, or nothing to delete them.</param>
public record CheckFilesDto([Required] IReadOnlyList<Guid> ItemIds, Guid? DestinationId);

/// <summary>What would happen.</summary>
/// <param name="Files">How many files there are, also in folders.</param>
/// <param name="Folders">How many folders are selected.</param>
/// <param name="Bytes">Their size.</param>
/// <param name="Confirm">What the user has to type first, for a lot of files.</param>
/// <param name="Conflicts">The names that the destination has already.</param>
/// <param name="Problems">What can't be done.</param>
/// <param name="Gains">The users who can see the files only afterwards.</param>
/// <param name="Loses">The users who can't see the files afterwards.</param>
/// <param name="IsOtherDrive">Whether the files have to be copied to another drive.</param>
public record FileCheckDto(int Files, int Folders, long Bytes, string? Confirm, IReadOnlyList<string> Conflicts, IReadOnlyList<FileProblemDto> Problems, IReadOnlyList<string> Gains, IReadOnlyList<string> Loses, bool IsOtherDrive);

/// <summary>Why something can't be done.</summary>
/// <param name="Name">The file or folder.</param>
/// <param name="Problem">The reason.</param>
public record FileProblemDto(string Name, string Problem);

/// <summary>What to delete.</summary>
/// <param name="ItemIds">The files and folders.</param>
/// <param name="Confirm">What the user typed, if it was asked for.</param>
public record DeleteFilesDto([Required] IReadOnlyList<Guid> ItemIds, string? Confirm);

/// <summary>What to move.</summary>
/// <param name="ItemIds">The files and folders.</param>
/// <param name="DestinationId">The folder to move them to.</param>
/// <param name="SkipExisting">Whether to leave out names that are taken. Otherwise they get a number.</param>
public record MoveFilesDto([Required] IReadOnlyList<Guid> ItemIds, [Required] Guid DestinationId, bool SkipExisting);

/// <summary>What to rename.</summary>
/// <param name="ItemId">The file or folder.</param>
/// <param name="Name">The new name. The extension of a file can be left out.</param>
public record RenameFileDto([Required] Guid ItemId, [Required] string Name);

/// <summary>A folder to make.</summary>
/// <param name="ParentId">Where.</param>
/// <param name="Name">The name.</param>
public record NewFolderDto([Required] Guid ParentId, [Required] string Name);

/// <summary>Which uploads to move into the library.</summary>
/// <param name="Keys">The uploads.</param>
/// <param name="SkipExisting">Whether to leave out names that are taken. Otherwise they get a number.</param>
public record MoveUploadsDto([Required] IReadOnlyList<string> Keys, bool SkipExisting);

/// <summary>Which deleted files to put back.</summary>
/// <param name="Ids">The deleted files.</param>
public record PutBackFilesDto([Required] IReadOnlyList<string> Ids);

/// <summary>Which deleted files to erase.</summary>
/// <param name="Ids">The deleted files.</param>
/// <param name="Password">The password of the user.</param>
public record EraseFilesDto([Required] IReadOnlyList<string> Ids, string? Password);

/// <summary>What is being done.</summary>
/// <param name="Id">The job.</param>
/// <param name="State">How far it is.</param>
/// <param name="Percent">How much is done.</param>
/// <param name="Error">Why it stopped.</param>
/// <param name="Result">What was done.</param>
public record FileJobDto(Guid Id, FileJobState State, int Percent, string? Error, FileOperationDto? Result);

/// <summary>Something that was done.</summary>
/// <param name="Id">The operation.</param>
/// <param name="Kind">What was done.</param>
/// <param name="User">Who did it.</param>
/// <param name="Time">When.</param>
/// <param name="CanUndo">Whether the user can undo it.</param>
/// <param name="IsUndone">Whether it was undone.</param>
/// <param name="Done">How many files and folders it worked for.</param>
/// <param name="Total">How many files and folders there were.</param>
/// <param name="Entries">The first files and folders, those with problems before the others.</param>
public record FileOperationDto(Guid Id, FileOperationKind Kind, string User, DateTime Time, bool CanUndo, bool IsUndone, int Done, int Total, IReadOnlyList<FileEntryDto> Entries);

/// <summary>A file or folder that was changed.</summary>
/// <param name="Name">The name.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="From">The folder that it was in.</param>
/// <param name="To">The folder that it is in.</param>
/// <param name="NewName">The new name, if it has another one.</param>
/// <param name="ItemId">The item, if there still is one.</param>
/// <param name="Error">Why it didn't work.</param>
public record FileEntryDto(string Name, bool IsFolder, string From, string? To, string? NewName, Guid? ItemId, string? Error);

/// <summary>What is in Jellyfin Deleted.</summary>
/// <param name="Files">The files and folders, the newest first.</param>
/// <param name="CanPutBack">Whether the user can put them back.</param>
/// <param name="CanErase">Whether the user can erase them.</param>
/// <param name="Drives">The Jellyfin Deleted folders. Only administrators see this.</param>
public record DeletedFilesDto(IReadOnlyList<DeletedFileDto> Files, bool CanPutBack, bool CanErase, IReadOnlyList<string> Drives);

/// <summary>A deleted file or folder.</summary>
/// <param name="Id">The entry.</param>
/// <param name="Name">The name.</param>
/// <param name="Place">The folder that it was in.</param>
/// <param name="User">Who deleted it.</param>
/// <param name="Time">When.</param>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="Files">How many files there are.</param>
/// <param name="Bytes">The size.</param>
/// <param name="IsOriginal">Whether it is only what was left after a move to another drive.</param>
/// <param name="IsAvailable">Whether its drive is connected.</param>
/// <param name="Path">Where it is. Only administrators see this.</param>
public record DeletedFileDto(string Id, string Name, string Place, string User, DateTime Time, bool IsFolder, int Files, long Bytes, bool IsOriginal, bool IsAvailable, string? Path);

/// <summary>How far a job is.</summary>
public enum FileJobState
{
    /// <summary>It waits for another job or a library scan.</summary>
    Waiting,

    /// <summary>It is running.</summary>
    Running,

    /// <summary>It ended.</summary>
    Finished
}

/// <summary>What was done.</summary>
public enum FileOperationKind
{
    /// <summary>Moved to Jellyfin Deleted.</summary>
    Delete,

    /// <summary>Taken out of Jellyfin Deleted again.</summary>
    PutBack,

    /// <summary>Removed from Jellyfin Deleted for good.</summary>
    Erase,

    /// <summary>Moved to another folder.</summary>
    Move,

    /// <summary>Renamed.</summary>
    Rename,

    /// <summary>A new folder.</summary>
    NewFolder,

    /// <summary>Uploads moved into the library.</summary>
    MoveUploads,

    /// <summary>Something else was undone.</summary>
    Undo
}

/// <summary>How far a file or folder is.</summary>
public enum FileEntryState
{
    /// <summary>Not started.</summary>
    Waiting,

    /// <summary>Done.</summary>
    Done,

    /// <summary>It didn't work.</summary>
    Failed
}

/// <summary>Something that was done, as it is stored.</summary>
public class FileOperation
{
    /// <summary>Gets or sets the ID.</summary>
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Gets or sets what was done.</summary>
    public FileOperationKind Kind { get; set; }

    /// <summary>Gets or sets who did it.</summary>
    public Guid UserId { get; set; }

    /// <summary>Gets or sets the name of the user.</summary>
    public string UserName { get; set; } = string.Empty;

    /// <summary>Gets or sets when it started.</summary>
    public DateTime Time { get; set; } = DateTime.UtcNow;

    /// <summary>Gets or sets a value indicating whether it ended. Otherwise it goes on after a restart.</summary>
    public bool IsFinished { get; set; }

    /// <summary>Gets or sets the files and folders.</summary>
    public IReadOnlyList<FileEntry> Entries { get; set; } = [];
}

/// <summary>A file or folder that is changed, as it is stored.</summary>
public class FileEntry
{
    /// <summary>Gets or sets the item.</summary>
    public Guid? ItemId { get; set; }

    /// <summary>Gets or sets the paths. The first one is the file or folder itself, the others are files that belong to it.</summary>
    public IReadOnlyList<FileStep> Steps { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether it is a folder.</summary>
    public bool IsFolder { get; set; }

    /// <summary>Gets or sets how many files there are.</summary>
    public int Files { get; set; }

    /// <summary>Gets or sets the size.</summary>
    public long Bytes { get; set; }

    /// <summary>Gets or sets how far it is.</summary>
    public FileEntryState State { get; set; }

    /// <summary>Gets or sets why it didn't work.</summary>
    public string? Error { get; set; }

    /// <summary>Gets or sets a value indicating whether it was undone or put back.</summary>
    public bool IsUndone { get; set; }

    /// <summary>Gets or sets a value indicating whether it was erased from Jellyfin Deleted.</summary>
    public bool IsErased { get; set; }

    /// <summary>Gets or sets the entry that this one undoes.</summary>
    public string? Source { get; set; }
}

/// <summary>A path that is moved, as it is stored.</summary>
public class FileStep
{
    /// <summary>Gets or sets where it was.</summary>
    public string From { get; set; } = string.Empty;

    /// <summary>Gets or sets where it goes.</summary>
    public string To { get; set; } = string.Empty;

    /// <summary>Gets or sets where the original goes after a copy to another drive.</summary>
    public string? Original { get; set; }
}
