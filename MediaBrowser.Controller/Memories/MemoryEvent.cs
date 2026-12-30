using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>What a folder name says about the files in it.</summary>
/// <param name="Key">The same for all folders of one event.</param>
/// <param name="Title">The title, or null if the folder only has a date.</param>
/// <param name="Year">The year.</param>
/// <param name="Month">The month.</param>
/// <param name="Day">The day, if the folder has one.</param>
/// <param name="IsCollection">Whether this is a backup or a month folder, which is no event of its own.</param>
/// <param name="TraditionKey">The key of a festival or birthday.</param>
/// <param name="Tradition">The name of a festival or birthday.</param>
/// <param name="Places">Words that can name the place.</param>
/// <param name="Visit">Which visit it was, if the name says so.</param>
public sealed record MemoryEvent(
    string Key,
    string? Title,
    int Year,
    int Month,
    int? Day,
    bool IsCollection,
    string? TraditionKey,
    string? Tradition,
    IReadOnlyList<string> Places,
    int? Visit = null)
{
    /// <summary>Gets the number of the month since year 0.</summary>
    public int MonthIndex => (Year * 12) + Month - 1;
}
