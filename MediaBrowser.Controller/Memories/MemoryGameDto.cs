using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A round of the guessing game.</summary>
/// <param name="Id">The id of the round. Another round has other photos.</param>
/// <param name="IsReady">Whether the dates were collected already. This takes a moment after a start.</param>
/// <param name="Streak">How many days in a row the user has finished a round.</param>
/// <param name="Points">The points of the user from all rounds.</param>
/// <param name="Questions">The questions. There are none if the user can open too few photos.</param>
public sealed record MemoryGameDto(
    string Id,
    bool IsReady,
    int Streak,
    int Points,
    IReadOnlyList<MemoryQuestionDto> Questions);
