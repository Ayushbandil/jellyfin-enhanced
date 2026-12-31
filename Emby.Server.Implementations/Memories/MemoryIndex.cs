using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Memories;

namespace Emby.Server.Implementations.Memories;

/// <summary>What is known about every photo and home video. It is made again every night and does not change in between.</summary>
internal sealed class MemoryIndex
{
    private MemoryIndex(IReadOnlyCollection<Entry> entries)
    {
        ById = entries.ToDictionary(e => e.Id);
        ByDay = entries
            .Where(e => e.IsExact)
            .GroupBy(e => GetDayKey(e.When.Month, e.When.Day))
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Entry>)g.ToList());
        ByEvent = entries
            .Where(e => e.Folder.Event is { IsCollection: false })
            .GroupBy(e => e.Folder.Event!.Key, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<Entry>)g.ToList(), StringComparer.Ordinal);

        Facts = ByEvent.ToDictionary(e => e.Key, e => EventFacts.Create(e.Value), StringComparer.Ordinal);
        Copies = entries
            .Where(e => e.IsExact && e.When.TimeOfDay != TimeSpan.Zero && e.Folder.Event is { IsCollection: false })
            .GroupBy(e => e.When)
            .Where(g => g.Select(e => e.Folder.Event!.Key).Distinct(StringComparer.Ordinal).Skip(1).Any())
            .SelectMany(g => g.Select(e => e.Id))
            .ToHashSet();

        var events = ByEvent.Values.Select(e => e[0].Folder.Event!).ToList();
        Events = events;
        Places = MemoryFolderParser.GetPlaces(events);
        Traditions = events
            .Where(e => e.TraditionKey is not null)
            .GroupBy(e => e.TraditionKey!, StringComparer.Ordinal)
            .Where(g => g.Select(e => e.Year).Distinct().Skip(1).Any())
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MemoryEvent>)g.ToList(), StringComparer.Ordinal);
    }

    public IReadOnlyDictionary<Guid, Entry> ById { get; }

    public IReadOnlyDictionary<int, IReadOnlyList<Entry>> ByDay { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<Entry>> ByEvent { get; }

    public IReadOnlyList<MemoryEvent> Events { get; }

    /// <summary>Gets what the photos of an event say about it.</summary>
    public IReadOnlyDictionary<string, EventFacts> Facts { get; }

    /// <summary>Gets photos that are in the folders of two events, going by the second they were taken.</summary>
    public IReadOnlySet<Guid> Copies { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<MemoryEvent>> Places { get; }

    public IReadOnlyDictionary<string, IReadOnlyList<MemoryEvent>> Traditions { get; }

    public static int GetDayKey(int month, int day) => (month * 100) + day;

    public static MemoryIndex Create(IEnumerable<Source> sources)
    {
        var folders = new Dictionary<string, MemoryFolder>(StringComparer.Ordinal);
        var entries = new Dictionary<Guid, Entry>();
        var latest = DateTime.Now.AddDays(1);
        foreach (var source in sources)
        {
            var directory = Path.GetDirectoryName(source.Path);
            if (string.IsNullOrEmpty(directory))
            {
                continue;
            }

            var name = Path.GetFileName(source.Path);
            // Small pictures are icons, forwarded images or previews
            var isSmall = !source.IsVideo && source is { Width: > 0, Height: > 0 } && Math.Min(source.Width, source.Height) < 500;
            if (isSmall || MemoryFolderParser.IsClutter(directory, name))
            {
                continue;
            }

            if (!folders.TryGetValue(directory, out var folder))
            {
                folders[directory] = folder = new MemoryFolder(directory, MemoryFolderParser.Parse(directory));
            }

            var (when, isExact, isOff) = GetDate(source.Date?.ToLocalTime(), name, folder.Event, latest);
            if (when is null)
            {
                continue;
            }

            var entry = new Entry(source.Id, folder, name, when.Value, isExact, source.IsVideo, source.Width > source.Height, isOff);
            if (entries.TryAdd(source.Id, entry))
            {
                folder.Samples.Add(source.Id);
            }
        }

        return new MemoryIndex(entries.Values);
    }

    private static (DateTime? When, bool IsExact, bool IsOff) GetDate(DateTime? taken, string name, MemoryEvent? memoryEvent, DateTime latest)
    {
        // Cameras without a set clock start at a year like 1980 or 2000-01-01
        if (taken is null || taken.Value.Year < 1990 || taken > latest || (taken.Value is { Year: 2000, DayOfYear: 1 }))
        {
            taken = MemoryFolderParser.GetFileNameDate(name);
            if (taken > latest)
            {
                taken = null;
            }
        }

        if (memoryEvent is null)
        {
            return (taken, taken is not null, false);
        }

        // A trip can cross into the next month. Further away, the clock of the camera was wrong. A backup has files of many months.
        if (taken is not null
            && (memoryEvent.IsCollection || Math.Abs((taken.Value.Year * 12) + taken.Value.Month - 1 - memoryEvent.MonthIndex) < 2))
        {
            return (taken, true, false);
        }

        return (new DateTime(memoryEvent.Year, memoryEvent.Month, memoryEvent.Day ?? 1, 0, 0, 0, DateTimeKind.Local), false, taken is not null);
    }

    /// <summary>What the photos of an event say about it.</summary>
    /// <param name="Start">The first day, without a few photos that are far off.</param>
    /// <param name="End">The last day, without a few photos that are far off.</param>
    /// <param name="Names">The words that tell it apart.</param>
    /// <param name="NightFolders">Folders with many photos from the night, where the clock was probably wrong.</param>
    internal sealed record EventFacts(DateTime? Start, DateTime? End, IReadOnlyList<string> Names, IReadOnlySet<MemoryFolder> NightFolders)
    {
        public static EventFacts Create(IReadOnlyList<Entry> entries)
        {
            var dates = entries.Where(e => e.IsExact).Select(e => e.When).Order().ToList();
            var night = entries
                .Where(e => e.IsExact)
                .GroupBy(e => e.Folder)
                .Where(g => g.Count(e => e.When.Hour < 5) * 5 > g.Count())
                .Select(g => g.Key)
                .ToHashSet();
            var title = entries[0].Folder.Event!.Title;
            return new(
                dates.Count == 0 ? null : dates[dates.Count / 20].Date,
                dates.Count == 0 ? null : dates[dates.Count - 1 - (dates.Count / 20)].Date,
                title is null ? [] : MemoryFolderParser.GetNames(title),
                night);
        }
    }

    internal sealed record Source(Guid Id, string Path, DateTime? Date, bool IsVideo, int Width, int Height);

    internal sealed record MemoryFolder(string Path, MemoryEvent? Event)
    {
        /// <summary>Gets the files, to find out who can open the folder.</summary>
        public List<Guid> Samples { get; } = [];
    }

    /// <summary>A photo or video.</summary>
    /// <param name="Id">The id.</param>
    /// <param name="Folder">Its folder.</param>
    /// <param name="Name">The file name.</param>
    /// <param name="When">The date, or the one of the folder.</param>
    /// <param name="IsExact">Whether the date is its own.</param>
    /// <param name="IsVideo">Whether it is a video.</param>
    /// <param name="IsLandscape">Whether it is wider than tall.</param>
    /// <param name="IsOff">Whether the file has a date far away from the one of its folder. The clock was wrong, or it is from another event.</param>
    internal sealed record Entry(Guid Id, MemoryFolder Folder, string Name, DateTime When, bool IsExact, bool IsVideo, bool IsLandscape, bool IsOff);
}
