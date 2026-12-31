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

    /// <summary>Gets or sets the last day with a finished round.</summary>
    public string? LastPlayed { get; set; }

    /// <summary>Gets or sets the number of days in a row up to <see cref="LastPlayed"/>.</summary>
    public int Streak { get; set; }

    internal sealed record Plan(MemoryKind Kind, string Key, Guid CoverId, List<Guid> ItemIds);

    internal sealed record Round(string Id, string Day, List<Question> Questions);

    internal sealed record Miss(string Day, Question Question);

    internal sealed record Question(MemoryQuestionKind Kind, List<Guid> ItemIds)
    {
        /// <summary>Gets the event that the question is about. Its title is only read while the user can open it.</summary>
        public string? EventKey { get; init; }

        public string? Place { get; init; }

        /// <summary>Gets keys of events for titles, otherwise dates, numbers or kinds of questions.</summary>
        public List<string>? Options { get; init; }

        public int CorrectOption { get; init; }

        public int? Dropped { get; init; }

        public Guid? Peek { get; init; }

        public bool IsAgain { get; init; }

        public Result? Result { get; init; }
    }

    internal sealed record Result(int Points, int Option);
}
