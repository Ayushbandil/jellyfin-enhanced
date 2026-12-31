#pragma warning disable SA1402, SA1649 // The small models are easier to read together
using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Persistence;

/// <summary>What Jellyfin would forget about a file when it is deleted.</summary>
/// <param name="Path">The path of the file or folder.</param>
/// <param name="Created">When it was added to the library.</param>
/// <param name="UserData">What users did with it.</param>
/// <param name="Links">The playlists and collections that have it.</param>
public record SavedItem(string Path, DateTime? Created, IReadOnlyList<SavedUserData> UserData, IReadOnlyList<SavedLink> Links);

/// <summary>What a user did with an item.</summary>
/// <param name="UserId">The user.</param>
/// <param name="Data">The favorite, the progress and so on.</param>
public record SavedUserData(Guid UserId, UserItemData Data);

/// <summary>An entry of a playlist or collection.</summary>
/// <param name="ParentId">The playlist or collection.</param>
/// <param name="Position">The position in it.</param>
public record SavedLink(Guid ParentId, int Position);
