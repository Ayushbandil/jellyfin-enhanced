using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A question about photos. It says nothing else about them before there is an answer.</summary>
/// <param name="Kind">What to guess.</param>
/// <param name="PhotoCount">The number of photos to show.</param>
/// <param name="Subject">The event or place that the question is about, or null.</param>
/// <param name="Options">What to choose from. If it is null, the photos are the options.</param>
/// <param name="Dropped">The number of the option that was taken away.</param>
/// <param name="Help">What help there is for this question.</param>
/// <param name="IsAgain">Whether the user missed this question some days ago.</param>
/// <param name="Answer">The answer, or null if there is none yet.</param>
public sealed record MemoryQuestionDto(
    MemoryQuestionKind Kind,
    int PhotoCount,
    string? Subject,
    IReadOnlyList<MemoryOptionDto>? Options,
    int? Dropped,
    IReadOnlyList<MemoryHelpKind> Help,
    bool IsAgain,
    MemoryAnswerDto? Answer);
