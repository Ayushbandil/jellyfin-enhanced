namespace MediaBrowser.Controller.Memories;

/// <summary>What to guess about a photo.</summary>
public enum MemoryQuestionKind
{
    /// <summary>Choose the event from four titles.</summary>
    Trip,

    /// <summary>Choose the month. Closer gives more points.</summary>
    When,

    /// <summary>Choose the event while only a detail shows. Earlier gives more points.</summary>
    Zoomed
}
