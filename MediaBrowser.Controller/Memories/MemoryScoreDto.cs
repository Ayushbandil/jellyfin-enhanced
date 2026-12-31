namespace MediaBrowser.Controller.Memories;

/// <summary>The points of a user in the guessing game.</summary>
/// <param name="Name">The name of the user.</param>
/// <param name="Points">The points of all rounds.</param>
/// <param name="IsMe">Whether this is the user who asks.</param>
public sealed record MemoryScoreDto(string Name, int Points, bool IsMe);
