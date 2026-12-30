using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A question about one photo. It says nothing about the photo before there is an answer.</summary>
/// <param name="Kind">What to guess.</param>
/// <param name="Options">The titles to choose from, or null.</param>
/// <param name="Answer">The answer, or null if there is none yet.</param>
public sealed record MemoryQuestionDto(MemoryQuestionKind Kind, IReadOnlyList<string>? Options, MemoryAnswerDto? Answer);
