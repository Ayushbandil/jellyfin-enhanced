using System;
using System.Collections.Generic;
using MediaBrowser.Controller.Memories;

namespace Emby.Server.Implementations.Memories;

/// <summary>What is saved for a user, in a file of its own so that Jellyfin's database stays as it is.</summary>
internal sealed class MemoryUserData
{
    /// <summary>Gets or sets what the user has hidden.</summary>
    public List<HiddenMemoryDto> Hidden { get; set; } = [];

    /// <summary>Gets or sets the memories of each day, by a date like 2026-12-30.</summary>
    public SortedDictionary<string, List<Plan>> Days { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the round of the game that is open.</summary>
    public Round? Game { get; set; }

    /// <summary>Gets or sets the points of all answers.</summary>
    public int Points { get; set; }

    /// <summary>Gets or sets the photos that were in the game, the latest ones last.</summary>
    public List<Guid> Seen { get; set; } = [];

    /// <summary>Gets or sets wrong answers that did not come back yet.</summary>
    public List<Miss> Missed { get; set; } = [];

    /// <summary>Gets or sets a value indicating whether the latest round had a question that came back.</summary>
    public bool HadAgain { get; set; }

    /// <summary>Gets or sets the last day with a finished round.</summary>
    public string? LastPlayed { get; set; }

    /// <summary>Gets or sets the number of days in a row up to <see cref="LastPlayed"/>.</summary>
    public int Streak { get; set; }

    internal sealed record Plan(MemoryKind Kind, string Key, Guid CoverId, List<Guid> ItemIds);

    internal sealed record Round(string Id, string Day, List<Question> Questions)
    {
        /// <summary>Gets the number of questions when it is complete. Rounds without it are.</summary>
        public int Count { get; init; }
    }

    internal sealed record Miss(string Day, Question Question);

    internal sealed record Question(MemoryQuestionKind Kind, List<Guid> ItemIds)
    {
        /// <summary>Gets the event that the question is about. Its title is only read while the user can open it.</summary>
        public string? EventKey { get; init; }

        public string? Place { get; init; }

        /// <summary>Gets keys of events for titles, otherwise dates or numbers.</summary>
        public List<string>? Options { get; init; }

        /// <summary>Gets the visits that the photos belong to.</summary>
        public List<VisitSlot>? Visits { get; init; }

        /// <summary>Gets the number of the right photo for each visit.</summary>
        public List<int>? Order { get; init; }

        /// <summary>Gets the number of photos at the start that are no option.</summary>
        public int Lead { get; init; }

        /// <summary>Gets the year that the question is about.</summary>
        public int? Year { get; init; }

        public int CorrectOption { get; init; }

        public int? Dropped { get; init; }

        public Guid? Peek { get; init; }

        public bool IsAgain { get; init; }

        /// <summary>Gets a value indicating whether the photos are the ones of the questions before. Only rounds of an older version have such a question.</summary>
        public bool IsFinale { get; init; }

        public Result? Result { get; init; }

        /// <summary>Finds the photo that the answer is about.</summary>
        /// <returns>The id.</returns>
        public Guid GetAnswerPhoto() => ItemIds[Options is null ? CorrectOption + Lead : 0];

        /// <summary>Counts the options.</summary>
        /// <returns>The number.</returns>
        public int GetOptionCount() => Options?.Count ?? ItemIds.Count - Lead;
    }

    internal sealed record VisitSlot(string EventKey, string Place, int Number);

    internal sealed record Result(int Points, int Option)
    {
        /// <summary>Gets the guessed photo for each visit.</summary>
        public List<int>? Order { get; init; }
    }
}
