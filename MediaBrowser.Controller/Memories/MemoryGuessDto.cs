namespace MediaBrowser.Controller.Memories;

/// <summary>A guess.</summary>
/// <param name="Option">The number of the chosen option.</param>
/// <param name="Stage">How often the detail had zoomed out.</param>
public sealed record MemoryGuessDto(int Option, int Stage);
