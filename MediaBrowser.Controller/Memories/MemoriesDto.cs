using System;
using System.Collections.Generic;

namespace MediaBrowser.Controller.Memories;

/// <summary>The memories of a day.</summary>
/// <param name="Date">The day, like 2026-12-30.</param>
/// <param name="IsReady">False while the server still collects the dates after a start.</param>
/// <param name="Memories">The memories.</param>
public sealed record MemoriesDto(string Date, bool IsReady, IReadOnlyList<MemoryDto> Memories);
