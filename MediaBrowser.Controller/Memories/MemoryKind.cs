namespace MediaBrowser.Controller.Memories;

/// <summary>Why a memory shows up.</summary>
public enum MemoryKind
{
    /// <summary>Photos taken on this date in an earlier year.</summary>
    OnThisDay,

    /// <summary>An event of this month in an earlier year.</summary>
    ThisMonth,

    /// <summary>The same place on different visits.</summary>
    ThenAndNow,

    /// <summary>The same festival or birthday across the years.</summary>
    Tradition,

    /// <summary>Any event that did not show up lately.</summary>
    Surprise
}
