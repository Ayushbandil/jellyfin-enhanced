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

    /// <summary>Gets or sets the round of each day that the user has opened, by date.</summary>
    public SortedDictionary<string, Round> Games { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Gets or sets the round for practice. It has no effect on the streak.</summary>
    public Round? ExtraGame { get; set; }

    /// <summary>Gets or sets the last day with a finished round.</summary>
    public string? LastPlayed { get; set; }

    /// <summary>Gets or sets the number of days in a row up to <see cref="LastPlayed"/>.</summary>
    public int Streak { get; set; }

    internal sealed record Plan(MemoryKind Kind, string Key, Guid CoverId, List<Guid> ItemIds);

    internal sealed record Round(string Id, List<Question> Questions);

    /// <summary>Options are keys of events, so that titles are only read while the user can open them.</summary>
    internal sealed record Question(MemoryQuestionKind Kind, Guid ItemId, string? EventKey, List<string>? Options, Result? Result);

    internal sealed record Result(int Points, int? Option, string? Month);
}
