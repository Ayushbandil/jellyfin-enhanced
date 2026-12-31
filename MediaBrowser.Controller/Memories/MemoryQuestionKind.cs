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

    /// <summary>The month of the only visit to a place, from its title.</summary>
    Once,

    /// <summary>The newest photo.</summary>
    Latest,

    /// <summary>The photo of an event, from its title.</summary>
    Find,

    /// <summary>The photo from the same event as the first one, which is no option.</summary>
    SameTrip,

    /// <summary>The photo that is not from the same year as the others.</summary>
    OddYear,

    /// <summary>The year of a festival or of the only visit to a place.</summary>
    Year,

    /// <summary>The oldest of several visits to a place.</summary>
    FirstVisit,

    /// <summary>Whether it was before, between or after two other events.</summary>
    Between,

    /// <summary>The day of a trip, counted from its first one.</summary>
    TripDay,

    /// <summary>Which photo is from which visit, for all photos at once.</summary>
    Visits
}
