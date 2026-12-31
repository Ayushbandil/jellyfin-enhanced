#pragma warning disable SA1402, SA1649 // The small models are easier to read together
using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Persistence;

/// <summary>An item whose file was moved.</summary>
/// <param name="OldId">The ID so far.</param>
/// <param name="NewId">The new ID. It is the same if only the path changes.</param>
/// <param name="NewPath">The new path.</param>
/// <param name="NewParentId">The folder that it is in now, or null for everything in a folder that was moved.</param>
/// <param name="Keys">The keys of what users did with the item, the old ones with the new ones.</param>
/// <param name="Paths">The old paths with the new ones, of what was moved and the files that belong to it.</param>
/// <param name="NewType">The new type, if it changes.</param>
public record ItemMove(Guid OldId, Guid NewId, string NewPath, Guid? NewParentId, IReadOnlyList<KeyValuePair<string, string>> Keys, IReadOnlyList<KeyValuePair<string, string>> Paths, string? NewType = null);

/// <summary>A file or folder that was moved or renamed.</summary>
/// <param name="IsFolder">Whether it is a folder.</param>
/// <param name="NewParent">The folder that it is in now.</param>
/// <param name="Paths">Its old path with the new one, then those of other files that belong to it.</param>
public record MovedPath(bool IsFolder, Folder NewParent, IReadOnlyList<KeyValuePair<string, string>> Paths);
