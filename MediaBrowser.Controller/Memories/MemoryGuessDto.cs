using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>A guess.</summary>
/// <param name="Option">The number of the chosen option.</param>
/// <param name="Stage">How often the detail had zoomed out.</param>
/// <param name="Order">The number of the photo for each visit, for a question about all of them.</param>
public sealed record MemoryGuessDto(int Option, int Stage, IReadOnlyList<int>? Order = null);
