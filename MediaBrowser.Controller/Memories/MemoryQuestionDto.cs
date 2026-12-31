using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A question about photos. It says nothing else about them before there is an answer.</summary>
/// <param name="Key">Goes with every answer, so that it is never for another question.</param>
/// <param name="Kind">What to guess.</param>
/// <param name="PhotoCount">The number of photos to show.</param>
/// <param name="Lead">The number of photos at the start that are no option.</param>
/// <param name="Subject">The event, place or year that the question is about, or null.</param>
/// <param name="Wording">The number of the wording, from 1 to 3.</param>
/// <param name="Options">What to choose from. If it is null, the photos are the options.</param>
/// <param name="Visits">The visits that the photos belong to, or null. Their order says nothing about the photos.</param>
/// <param name="Dropped">The number of the option that was taken away.</param>
/// <param name="Help">What help there is for this question.</param>
/// <param name="IsFinale">Whether the photos are the ones of the questions before.</param>
/// <param name="IsAgain">Whether the user missed this question some days ago.</param>
/// <param name="Answer">The answer, or null if there is none yet.</param>
public sealed record MemoryQuestionDto(
    string Key,
    MemoryQuestionKind Kind,
    int PhotoCount,
    int Lead,
    string? Subject,
    int Wording,
    IReadOnlyList<MemoryOptionDto>? Options,
    IReadOnlyList<MemoryOptionDto>? Visits,
    int? Dropped,
    IReadOnlyList<MemoryHelpKind> Help,
    bool IsFinale,
    bool IsAgain,
    MemoryAnswerDto? Answer);
