using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A round of the guessing game.</summary>
/// <param name="Id">The id of the round. Another round has other photos.</param>
/// <param name="IsReady">Whether the dates were collected already. This takes a moment after a start.</param>
/// <param name="Streak">How many days in a row the user has finished the daily round.</param>
/// <param name="FirstMonth">The earliest month to choose, like 2013-08.</param>
/// <param name="LastMonth">The latest month to choose.</param>
/// <param name="Questions">The questions. There are none if the user can open too few photos.</param>
public sealed record MemoryGameDto(
    string Id,
    bool IsReady,
    int Streak,
    string? FirstMonth,
    string? LastMonth,
    IReadOnlyList<MemoryQuestionDto> Questions);
