using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>What is behind a photo.</summary>
/// <param name="Title">The title of the event, or null.</param>
/// <param name="Start">The date of the photo, like 2026-12-30, or null if the user can't open it any more.</param>
/// <param name="HasDay">Whether the day of the date is known, not only the month.</param>
/// <param name="ItemIds">The photo and others of the event.</param>
public sealed record MemoryStoryDto(string? Title, string? Start, bool HasDay, IReadOnlyList<Guid> ItemIds);
