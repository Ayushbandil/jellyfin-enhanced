using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>What was guessed, and what is right.</summary>
/// <param name="Points">The points, 1000 at most.</param>
/// <param name="Option">The number of the chosen option.</param>
/// <param name="CorrectOption">The number of the right option.</param>
/// <param name="Stories">The stories of the photos.</param>
public sealed record MemoryAnswerDto(int Points, int Option, int CorrectOption, IReadOnlyList<MemoryStoryDto> Stories);
