using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>What was guessed, and the story of the photo.</summary>
/// <param name="Points">The points, 1000 at most.</param>
/// <param name="Option">The number of the chosen title.</param>
/// <param name="CorrectOption">The number of the right title.</param>
/// <param name="Month">The chosen month, like 2026-12.</param>
/// <param name="Title">The title of the event, or null.</param>
/// <param name="Start">The date of the photo, like 2026-12-30, or null if the user can't open it any more.</param>
/// <param name="HasDay">Whether the day of the date is known, not only the month.</param>
/// <param name="ItemIds">The photo and others of the event.</param>
public sealed record MemoryAnswerDto(
    int Points,
    int? Option,
    int? CorrectOption,
    string? Month,
    string? Title,
    string? Start,
    bool HasDay,
    IReadOnlyList<Guid> ItemIds);
