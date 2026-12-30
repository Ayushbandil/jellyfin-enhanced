namespace MediaBrowser.Controller.Memories;

/// <summary>Something a user does not want to see in memories.</summary>
/// <param name="Type">Event, Date, Place, Tradition or Item.</param>
/// <param name="Key">What it is.</param>
/// <param name="Name">How to show it, null for dates.</param>
public sealed record HiddenMemoryDto(string Type, string Key, string? Name);
