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

    internal sealed record Plan(MemoryKind Kind, string Key, Guid CoverId, List<Guid> ItemIds);
}
