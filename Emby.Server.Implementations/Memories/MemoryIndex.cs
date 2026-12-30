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

            var (when, isExact) = GetDate(source.Date?.ToLocalTime(), name, folder.Event, latest);
            if (when is null)
            {
                continue;
            }

            var entry = new Entry(source.Id, folder, name, when.Value, isExact, source.IsVideo, source.Width > source.Height);
            if (entries.TryAdd(source.Id, entry))
            {
                folder.Samples.Add(source.Id);
            }
        }

        return new MemoryIndex(entries.Values);
    }

    private static (DateTime? When, bool IsExact) GetDate(DateTime? taken, string name, MemoryEvent? memoryEvent, DateTime latest)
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
            return (taken, taken is not null);
        }

        // A trip can cross into the next month. Further away, the clock of the camera was wrong. A backup has files of many months.
        if (taken is not null
            && (memoryEvent.IsCollection || Math.Abs((taken.Value.Year * 12) + taken.Value.Month - 1 - memoryEvent.MonthIndex) < 2))
        {
            return (taken, true);
        }

        return (new DateTime(memoryEvent.Year, memoryEvent.Month, memoryEvent.Day ?? 1, 0, 0, 0, DateTimeKind.Local), false);
    }

    internal sealed record Source(Guid Id, string Path, DateTime? Date, bool IsVideo, int Width, int Height);

    internal sealed record MemoryFolder(string Path, MemoryEvent? Event)
    {
        /// <summary>Gets the files, to find out who can open the folder.</summary>
        public List<Guid> Samples { get; } = [];
    }

    internal sealed record Entry(Guid Id, MemoryFolder Folder, string Name, DateTime When, bool IsExact, bool IsVideo, bool IsLandscape);
}
