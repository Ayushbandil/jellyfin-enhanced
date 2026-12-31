using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>What was guessed, and what is right.</summary>
/// <param name="Points">The points, 10 at most.</param>
/// <param name="Option">The number of the chosen option.</param>
/// <param name="CorrectOption">The number of the right option.</param>
/// <param name="Stories">The stories of the photos.</param>
/// <param name="Chosen">The month of the event that was chosen by mistake, like 2026-12, or null.</param>
/// <param name="YearsAgo">How many years ago the photo was taken in this week, or null.</param>
/// <param name="Visit">The number of this visit to the place, or null.</param>
/// <param name="VisitCount">The number of visits to the place, or null.</param>
/// <param name="Order">The guessed photo for each visit, or null.</param>
/// <param name="CorrectOrder">The right photo for each visit, or null.</param>
public sealed record MemoryAnswerDto(
    int Points,
    int Option,
    int CorrectOption,
    IReadOnlyList<MemoryStoryDto> Stories,
    string? Chosen = null,
    int? YearsAgo = null,
    int? Visit = null,
    int? VisitCount = null,
    IReadOnlyList<int>? Order = null,
    IReadOnlyList<int>? CorrectOrder = null);
