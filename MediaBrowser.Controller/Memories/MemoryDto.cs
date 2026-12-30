using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>One memory.</summary>
/// <param name="Id">The id.</param>
/// <param name="Kind">Why it shows up.</param>
/// <param name="Title">The title from the folder names, or null.</param>
/// <param name="Start">The first date, like 2026-12-30.</param>
/// <param name="HasDay">Whether the day of the date is known, not only the month.</param>
/// <param name="Years">The years it is from.</param>
/// <param name="CoverId">The item of the picture.</param>
/// <param name="CoverTag">The version of the picture.</param>
/// <param name="ItemIds">The photos and videos, in order.</param>
/// <param name="VideoCount">How many of them are videos.</param>
/// <param name="Hide">What hiding this memory hides.</param>
public sealed record MemoryDto(
    string Id,
    MemoryKind Kind,
    string? Title,
    string Start,
    bool HasDay,
    IReadOnlyList<int> Years,
    Guid CoverId,
    string? CoverTag,
    IReadOnlyList<Guid> ItemIds,
    int VideoCount,
    IReadOnlyList<HiddenMemoryDto> Hide);
