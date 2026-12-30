namespace MediaBrowser.Controller.Memories;

/// <summary>A guess.</summary>
/// <param name="Option">The number of the chosen title.</param>
/// <param name="Month">The chosen month, like 2026-12.</param>
/// <param name="Stage">How often the detail had zoomed out.</param>
public sealed record MemoryGuessDto(int? Option, string? Month, int Stage);
