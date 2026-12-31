namespace MediaBrowser.Controller.Memories;

/// <summary>Something to choose. It has one of these.</summary>
/// <param name="Title">The title of an event.</param>
/// <param name="Visit">The number of a visit.</param>
/// <param name="Date">A month or day, like 2026-12 or 2026-12-30.</param>
/// <param name="Hour">An hour of the day, from 0.</param>
/// <param name="Day">The day of a trip, from 1.</param>
public sealed record MemoryOptionDto(string? Title = null, int? Visit = null, string? Date = null, int? Hour = null, int? Day = null);
