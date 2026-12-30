namespace MediaBrowser.Controller.Memories;

/// <summary>What to guess about a photo. There are always three or four options.</summary>
public enum MemoryQuestionKind
{
    /// <summary>The event, from its title.</summary>
    Trip,

    /// <summary>The month.</summary>
    When,

    /// <summary>The event while only a detail shows. Earlier gives more points.</summary>
    Zoomed,

    /// <summary>The day of an event, from the date of the photo.</summary>
    Day,

    /// <summary>Which visit to a place it was.</summary>
    Visit,

    /// <summary>The time of the day.</summary>
    Time,

    /// <summary>The photo that is not from the same event as the others.</summary>
    Odd,

    /// <summary>The oldest photo.</summary>
    First,

    /// <summary>No question yet, the user chooses the next one.</summary>
    Door,

    /// <summary>The month of the only visit to a place, from its title.</summary>
    Once
}
