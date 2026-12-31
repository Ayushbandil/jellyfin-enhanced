using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Extensions.Json;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Dto;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Controller.Session;
using MediaBrowser.Model.Drawing;
using MediaBrowser.Model.Entities;
using Microsoft.Extensions.Logging;
using Entry = Emby.Server.Implementations.Memories.MemoryIndex.Entry;
using Plan = Emby.Server.Implementations.Memories.MemoryUserData.Plan;

namespace Emby.Server.Implementations.Memories;

/// <inheritdoc />
public sealed partial class MemoryService : IMemoryService
{
    private const int DaysAhead = 7;
    private const int DaysKept = 60;
    private const int MaxItems = 15;
    private const int MinItems = 3;
    private const int MaxVideos = 5;
    private static readonly TimeSpan _burst = TimeSpan.FromSeconds(10);
    private static readonly JsonSerializerOptions _json = JsonDefaults.Options;

    private readonly ILogger<MemoryService> _logger;
    private readonly ILibraryManager _libraryManager;
    private readonly IUserManager _userManager;
    private readonly IImageProcessor _imageProcessor;
    private readonly ISessionManager _sessionManager;
    private readonly string _folder;
    private readonly Lock _lock = new();
    private readonly ConcurrentDictionary<Guid, Access> _access = new();
    private volatile MemoryIndex? _index;

    /// <summary>Initializes a new instance of the <see cref="MemoryService"/> class.</summary>
    /// <param name="logger">The logger.</param>
    /// <param name="libraryManager">The library manager.</param>
    /// <param name="userManager">The user manager.</param>
    /// <param name="imageProcessor">The image processor.</param>
    /// <param name="sessionManager">The session manager.</param>
    /// <param name="paths">The paths.</param>
    public MemoryService(
        ILogger<MemoryService> logger,
        ILibraryManager libraryManager,
        IUserManager userManager,
        IImageProcessor imageProcessor,
        ISessionManager sessionManager,
        IApplicationPaths paths)
    {
        _logger = logger;
        _libraryManager = libraryManager;
        _userManager = userManager;
        _imageProcessor = imageProcessor;
        _sessionManager = sessionManager;
        _folder = Path.Combine(paths.DataPath, "memories");
    }

    /// <inheritdoc />
    public ImageProcessingOptions? GetCoverOptions(BaseItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var image = item.GetImageInfo(ImageType.Primary, 0);
        return image is null ? null : new ImageProcessingOptions
        {
            Item = item,
            ItemId = item.Id,
            Image = image,
            FillWidth = 720,
            FillHeight = 720,
            Quality = 85,
            SupportedOutputFormats = [ImageFormat.Jpg]
        };
    }

    /// <inheritdoc />
    public void Gather(IProgress<double> progress, CancellationToken cancellationToken)
    {
        var photos = GetSources(BaseItemKind.Photo);
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(50);
        var videos = GetSources(BaseItemKind.Video);
        cancellationToken.ThrowIfCancellationRequested();
        progress.Report(80);

        var index = MemoryIndex.Create(photos.Concat(videos));
        _index = index;
        _logger.LogInformation(
            "Memories: {Files} photos and videos, {Events} events, {Places} places with several visits, {Traditions} traditions",
            index.ById.Count,
            index.Events.Count,
            index.Places.Count,
            index.Traditions.Count);
        progress.Report(100);
    }

    /// <inheritdoc />
    public async Task PrepareAsync(IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (_index is null)
        {
            Gather(new Progress<double>(), cancellationToken);
        }

        var today = DateTime.Today;
        var covers = new HashSet<Guid>();
        foreach (var user in _userManager.GetUsers().ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var viewer = new Viewer(this, _index!, user);
            lock (_lock)
            {
                var data = Load(user.Id);
                for (var i = 0; i < DaysAhead; i++)
                {
                    // What someone may have seen today stays, later days can still get better
                    var date = today.AddDays(i);
                    if (i > 0 || !data.Days.ContainsKey(GetKey(date)))
                    {
                        data.Days[GetKey(date)] = Choose(viewer, data, date);
                    }

                    covers.UnionWith(data.Days[GetKey(date)].Select(p => p.CoverId));
                }

                Save(user.Id, data);
            }
        }

        var done = 0;
        foreach (var id in covers)
        {
            // One picture at a time, and not while someone is watching
            while (_sessionManager.Sessions.Any(s => s.NowPlayingItem is not null))
            {
                await Task.Delay(TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();
            var options = _libraryManager.GetItemById(id) is { } item ? GetCoverOptions(item) : null;
            if (options is not null)
            {
                try
                {
                    await _imageProcessor.ProcessImage(options).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Memories: no cover for {Path}", options.Item.Path);
                }
            }

            progress.Report(100.0 * ++done / covers.Count);
        }
    }

    /// <inheritdoc />
    public void CleanUp(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(_folder))
        {
            return;
        }

        var users = _userManager.GetUsersIds().ToHashSet();
        var oldest = GetKey(DateTime.Today.AddDays(-DaysKept));
        foreach (var file in Directory.EnumerateFiles(_folder, "*.json").ToList())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Guid.TryParse(Path.GetFileNameWithoutExtension(file), out var userId))
            {
                continue;
            }

            if (!users.Contains(userId))
            {
                File.Delete(file);
                continue;
            }

            lock (_lock)
            {
                var data = Load(userId);
                var old = data.Days.Keys.Where(d => string.CompareOrdinal(d, oldest) < 0).ToList();
                old.ForEach(d => data.Days.Remove(d));

                // Hidden photos stay in the list even if the file is gone, because its drive may only be unplugged
                if (old.Count > 0)
                {
                    Save(userId, data);
                }
            }
        }
    }

    /// <inheritdoc />
    public MemoriesDto GetMemories(User user, DateTime date)
    {
        ArgumentNullException.ThrowIfNull(user);
        date = date.Date;
        if (_index is not { } index)
        {
            return new(GetKey(date), false, []);
        }

        var viewer = new Viewer(this, index, user);
        lock (_lock)
        {
            var data = Load(user.Id);
            var hidden = new Hidden(data.Hidden);
            data.Days.TryGetValue(GetKey(date), out var plans);
            var memories = Describe(plans ?? [], viewer, hidden);
            if (memories.Count == 0)
            {
                plans = Choose(viewer, data, date);
                memories = Describe(plans, viewer, hidden);
                if (date == DateTime.Today && plans.Count > 0)
                {
                    data.Days[GetKey(date)] = plans;
                    Save(user.Id, data);
                }
            }

            return new(GetKey(date), true, memories);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HiddenMemoryDto> GetHidden(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        MemoryUserData data;
        lock (_lock)
        {
            data = Load(user.Id);
        }

        if (_index is not { } index)
        {
            return [];
        }

        // Names of folders the user can't open any more stay private too
        var viewer = new Viewer(this, index, user) { IncludeOffline = true };
        return data.Hidden.Select(h => h with { Name = GetName(h.Type, h.Key, viewer) }).ToList();
    }

    /// <inheritdoc />
    public bool Hide(User user, HiddenMemoryDto hidden)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(hidden);
        if (_index is not { } index)
        {
            return false;
        }

        if (hidden.Type == "Item" && Guid.TryParse(hidden.Key, out var itemId))
        {
            hidden = hidden with { Key = itemId.ToString("N") };
        }

        var isDate = hidden.Type == "Date" && DateTime.TryParseExact(hidden.Key, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
        if (!isDate && GetName(hidden.Type, hidden.Key, new Viewer(this, index, user)) is null)
        {
            return false;
        }

        lock (_lock)
        {
            var data = Load(user.Id);
            if (!data.Hidden.Any(h => h.Type == hidden.Type && h.Key == hidden.Key))
            {
                data.Hidden.Add(new(hidden.Type, hidden.Key, null));
                Save(user.Id, data);
            }
        }

        return true;
    }

    /// <inheritdoc />
    public void Unhide(User user, string type, string key)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_lock)
        {
            var data = Load(user.Id);
            if (data.Hidden.RemoveAll(h => h.Type == type && h.Key == key) > 0)
            {
                Save(user.Id, data);
            }
        }
    }

    private static string GetKey(DateTime date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A number that looks random, but stays the same for a user and a day.</summary>
    private static uint GetNumber(Guid userId, DateTime date, string key)
    {
        var hash = 2166136261;
        foreach (var value in Encoding.UTF8.GetBytes(userId.ToString("N") + GetKey(date) + key))
        {
            hash = (hash ^ value) * 16777619;
        }

        return hash ^ (hash >> 15);
    }

    /// <summary>Gets what is known about the folders that a user can open. It is forgotten after a minute, with a change of the user and with new dates.</summary>
    private ConcurrentDictionary<MemoryIndex.MemoryFolder, bool> GetAccess(MemoryIndex index, User user)
    {
        var access = _access.GetValueOrDefault(user.Id);
        if (access is null || access.Index != index || access.UserVersion != user.RowVersion || access.End < DateTime.UtcNow)
        {
            access = new(index, user.RowVersion, DateTime.UtcNow.AddMinutes(1), new(ReferenceEqualityComparer.Instance));
            _access[user.Id] = access;
        }

        return access.Folders;
    }

    private IEnumerable<MemoryIndex.Source> GetSources(BaseItemKind kind)
        => _libraryManager.GetItemList(new InternalItemsQuery
        {
            IncludeItemTypes = [kind],
            IsVirtualItem = false,
            Recursive = true,
            DtoOptions = new DtoOptions(false) { EnableImages = false }
        })
            .Where(i => i.IsFileProtocol && !string.IsNullOrEmpty(i.Path))
            .Select(i => i is Photo { Orientation: ImageOrientation.LeftTop or ImageOrientation.RightTop or ImageOrientation.RightBottom or ImageOrientation.LeftBottom }
                ? new MemoryIndex.Source(i.Id, i.Path, i.PremiereDate, false, i.Height, i.Width)
                : new MemoryIndex.Source(i.Id, i.Path, i.PremiereDate, kind == BaseItemKind.Video, i.Width, i.Height));

    private List<Plan> Choose(Viewer viewer, MemoryUserData data, DateTime date)
    {
        var index = viewer.Index;
        var hidden = new Hidden(data.Hidden);
        var result = new List<Plan>();
        var usedEvents = new HashSet<string>(StringComparer.Ordinal);

        // When each memory was there the last time before this day
        var lastShown = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (day, plans) in data.Days)
        {
            var ago = (date - DateTime.ParseExact(day, "yyyy-MM-dd", CultureInfo.InvariantCulture)).Days;
            if (ago > 0)
            {
                plans.ForEach(p => lastShown[p.Kind + p.Key] = ago);
            }
        }

        int GetAgo(MemoryKind kind, string key) => lastShown.GetValueOrDefault(kind + key, DaysKept);
        List<Entry> GetEvent(string key) => viewer.Filter(index.ByEvent[key], hidden);

        void Add(MemoryKind kind, string key, IReadOnlyList<IReadOnlyList<Entry>> groups)
        {
            var items = groups.SelectMany(g => Pick(g, MaxItems / groups.Count, viewer)).OrderBy(e => e.When).ThenBy(e => e.Name, StringComparer.Ordinal).ToList();
            if (items.Count >= MinItems)
            {
                result.Add(new(kind, key, GetCover(items, viewer).Id, items.ConvertAll(e => e.Id)));
            }
        }

        // Photos of this very day
        var days = index.ByDay.GetValueOrDefault(MemoryIndex.GetDayKey(date.Month, date.Day), []).AsEnumerable();
        if (date is { Month: 2, Day: 28 } && !DateTime.IsLeapYear(date.Year))
        {
            days = days.Concat(index.ByDay.GetValueOrDefault(MemoryIndex.GetDayKey(2, 29), []));
        }

        foreach (var year in viewer.Filter(days.Where(e => e.When.Year < date.Year), hidden)
            .GroupBy(e => e.When.Date)
            .OrderByDescending(g => g.Key))
        {
            var entries = year.ToList();
            var count = result.Count;
            if (count < 4)
            {
                Add(MemoryKind.OnThisDay, GetKey(year.Key), [entries]);
            }

            if (result.Count > count && GetMainEvent(entries) is { } main)
            {
                usedEvents.Add(main.Key);
            }
        }

        // Events of this month. The closest to this day come first, unless they were there in the last days.
        var events = index.Events
            .Where(e => e.Month == date.Month && e.Year < date.Year && !usedEvents.Contains(e.Key) && !hidden.HasEvent(e))
            .Select(e => (Event: e, Entries: GetEvent(e.Key)))
            .Where(e => e.Entries.Count >= MinItems)
            .OrderBy(e => GetDistance(e.Entries, date) + Math.Max(0, 5 * (6 - GetAgo(MemoryKind.ThisMonth, e.Event.Key))))
            .ThenBy(e => GetNumber(viewer.User.Id, date, e.Event.Key))
            .Take(3)
            .ToList();
        foreach (var (item, entries) in events)
        {
            usedEvents.Add(item.Key);
            Add(MemoryKind.ThisMonth, item.Key, [entries]);
        }

        // The same place again, and the same festival in its season
        AddGroup(MemoryKind.ThenAndNow, index.Places, _ => true);
        AddGroup(MemoryKind.Tradition, index.Traditions, g => g.Any(e => e.Month == date.Month));

        // Anything else
        var surprises = index.Events
            .Where(e => e.Month != date.Month && e.MonthIndex < (date.Year * 12) + date.Month - 2 && e.Title is not null && !hidden.HasEvent(e))
            .OrderByDescending(e => GetAgo(MemoryKind.Surprise, e.Key))
            .ThenBy(e => GetNumber(viewer.User.Id, date, e.Key));
        foreach (var item in surprises)
        {
            var count = result.Count;
            Add(MemoryKind.Surprise, item.Key, [GetEvent(item.Key)]);
            if (result.Count > count)
            {
                break;
            }
        }

        return result;

        void AddGroup(MemoryKind kind, IReadOnlyDictionary<string, IReadOnlyList<MemoryEvent>> groups, Func<IReadOnlyList<MemoryEvent>, bool> isInSeason)
        {
            var candidates = groups
                .Where(g => isInSeason(g.Value) && !hidden.Has(kind == MemoryKind.Tradition ? "Tradition" : "Place", g.Key))
                .OrderByDescending(g => GetAgo(kind, g.Key))
                .ThenBy(g => GetNumber(viewer.User.Id, date, g.Key));
            foreach (var (key, members) in candidates)
            {
                // Someone may only see one of the visits, which is nothing to compare
                var visits = members
                    .Where(e => !hidden.HasEvent(e) && e.MonthIndex <= (date.Year * 12) + date.Month - 1)
                    .Select(e => GetEvent(e.Key))
                    .Where(e => e.Count > 0)
                    .GroupBy(e => kind == MemoryKind.Tradition ? e[0].Folder.Event!.Year : e[0].Folder.Event!.MonthIndex)
                    .Select(g => (IReadOnlyList<Entry>)g.SelectMany(e => e).ToList())
                    .OrderBy(e => e[0].Folder.Event!.MonthIndex)
                    .ToList();
                if (visits.Count < 2 || visits[^1][0].Folder.Event!.MonthIndex - visits[0][0].Folder.Event!.MonthIndex < 2)
                {
                    continue;
                }

                // The first visit and the latest ones
                var count = result.Count;
                Add(kind, key, visits.Count <= MaxVideos ? visits : [visits[0], .. visits.TakeLast(MaxVideos - 1)]);
                if (result.Count > count)
                {
                    return;
                }
            }
        }
    }

    private static int GetDistance(List<Entry> entries, DateTime date)
    {
        var days = entries.Where(e => e.IsExact || e.Folder.Event!.Day is not null).Select(e => Math.Abs(e.When.Day - date.Day)).ToList();
        return days.Count == 0 ? 15 : days.Min();
    }

    private static MemoryEvent? GetMainEvent(IReadOnlyCollection<Entry> entries)
    {
        var main = entries
            .Where(e => e.Folder.Event is { IsCollection: false, Title: not null })
            .GroupBy(e => e.Folder.Event!.Key, StringComparer.Ordinal)
            .MaxBy(g => g.Count());
        return main is not null && main.Count() * 10 >= entries.Count * 6 ? main.First().Folder.Event : null;
    }

    /// <summary>Picks files that are spread over the whole time, without near duplicates.</summary>
    private static List<Entry> Pick(IReadOnlyList<Entry> entries, int max, Viewer viewer)
    {
        var kept = new List<Entry>();
        var names = new HashSet<(string, DateTime)>();
        foreach (var entry in entries.OrderBy(e => e.When).ThenBy(e => e.Name, StringComparer.Ordinal))
        {
            // The same file in two folders
            if (!names.Add((entry.Name.ToUpperInvariant(), entry.When)))
            {
                continue;
            }

            var last = kept.Count > 0 ? kept[^1] : null;
            if (last is not null && entry.IsExact && last.IsExact && !entry.IsVideo && !last.IsVideo && entry.When.TimeOfDay != TimeSpan.Zero && entry.When - last.When < _burst)
            {
                if (viewer.IsFavorite(entry) && !viewer.IsFavorite(last))
                {
                    kept[^1] = entry;
                }

                continue;
            }

            kept.Add(entry);
        }

        var photos = kept.Where(e => !e.IsVideo).ToList();
        var videos = kept.Where(e => e.IsVideo).ToList();
        var videoCount = photos.Count == 0 ? max : Math.Min(videos.Count, Math.Max(max / 3, max - photos.Count));
        return [.. Spread(photos, max - Math.Min(videoCount, videos.Count)), .. Spread(videos, videoCount)];

        List<Entry> Spread(List<Entry> list, int count)
        {
            if (list.Count <= count)
            {
                return list.Where(viewer.CanOpen).ToList();
            }

            var result = new List<Entry>();
            for (var i = 0; i < count; i++)
            {
                var start = (int)((long)list.Count * i / count);
                var end = (int)((long)list.Count * (i + 1) / count);
                var part = list.GetRange(start, end - start);
                var middle = part[part.Count / 2];
                var choice = part.OrderByDescending(viewer.IsFavorite).ThenByDescending(e => e == middle).Take(3).FirstOrDefault(viewer.CanOpen);
                if (choice is not null)
                {
                    result.Add(choice);
                }
            }

            return result;
        }
    }

    private static Entry GetCover(List<Entry> items, Viewer viewer)
        => items
            .Select((entry, i) => (entry, distance: Math.Abs(i - (items.Count / 2))))
            .OrderBy(e => e.entry.IsVideo)
            .ThenByDescending(e => viewer.IsFavorite(e.entry))
            .ThenByDescending(e => e.entry.IsLandscape)
            .ThenBy(e => e.distance)
            .First().entry;

    /// <summary>Turns plans into what the user sees. Everything in it comes from files that this user can open now.</summary>
    private List<MemoryDto> Describe(IEnumerable<Plan> plans, Viewer viewer, Hidden hidden)
    {
        var result = new List<MemoryDto>();
        foreach (var plan in plans)
        {
            var items = viewer.Filter(plan.ItemIds.Select(id => viewer.Index.ById.GetValueOrDefault(id)).OfType<Entry>(), hidden)
                .Where(viewer.CanOpen)
                .ToList();
            var events = items.Select(e => e.Folder.Event).OfType<MemoryEvent>().Distinct().ToList();
            var years = items.Select(e => e.Folder.Event is { IsCollection: false } ev && plan.Kind != MemoryKind.OnThisDay ? ev.Year : e.When.Year).Distinct().Order().ToList();
            var isHidden = plan.Kind switch
            {
                MemoryKind.ThenAndNow => hidden.Has("Place", plan.Key) || events.Select(e => e.MonthIndex).Distinct().Count() < 2,
                MemoryKind.Tradition => hidden.Has("Tradition", plan.Key) || years.Count < 2,
                _ => false
            };
            if (items.Count < MinItems || isHidden)
            {
                continue;
            }

            var first = items[0];
            string? title;
            List<HiddenMemoryDto> hide = [];
            switch (plan.Kind)
            {
                case MemoryKind.OnThisDay:
                    var main = GetMainEvent(items);
                    title = main?.Title;
                    hide.Add(new("Date", plan.Key, null));
                    if (main is not null)
                    {
                        hide.Add(new("Event", main.Key, main.Title));
                    }

                    break;
                case MemoryKind.ThenAndNow:
                    title = MemoryFolderParser.GetPlaceName(events[^1].Title ?? plan.Key, plan.Key);
                    hide.Add(new("Place", plan.Key, title));
                    break;
                case MemoryKind.Tradition:
                    title = events[^1].Tradition;
                    hide.Add(new("Tradition", plan.Key, title));
                    break;
                default:
                    title = first.Folder.Event?.Title;
                    hide.Add(new("Event", plan.Key, title));
                    break;
            }

            var cover = items.Find(e => e.Id.Equals(plan.CoverId)) ?? GetCover(items, viewer);
            var coverItem = _libraryManager.GetItemById(cover.Id);
            var image = coverItem?.GetImageInfo(ImageType.Primary, 0);
            result.Add(new(
                plan.Kind + "-" + GetNumber(viewer.User.Id, default, plan.Key).ToString("x8", CultureInfo.InvariantCulture),
                plan.Kind,
                title,
                GetKey(first.When),
                first.IsExact || first.Folder.Event?.Day is not null,
                years,
                cover.Id,
                image is null ? null : _imageProcessor.GetImageCacheTag(coverItem!, image),
                items.ConvertAll(e => e.Id),
                items.Count(e => e.IsVideo),
                hide));
        }

        return result;
    }

    /// <summary>Gets the name of something that can be hidden, or null if this user has no such thing.</summary>
    private static string? GetName(string type, string key, Viewer viewer)
    {
        string? GetEventTitle(MemoryEvent item)
            => viewer.Index.ByEvent[item.Key].FirstOrDefault(viewer.CanSee)?.Folder.Event is { } seen ? seen.Title ?? item.Key.TrimEnd('|') : null;

        switch (type)
        {
            case "Event":
                return viewer.Index.ByEvent.TryGetValue(key, out var entries) ? GetEventTitle(entries[0].Folder.Event!) : null;
            case "Place":
                return viewer.Index.Places.GetValueOrDefault(key)?.Select(GetEventTitle).OfType<string>().Select(t => MemoryFolderParser.GetPlaceName(t, key)).FirstOrDefault();
            case "Tradition":
                return viewer.Index.Traditions.GetValueOrDefault(key)?.FirstOrDefault(e => GetEventTitle(e) is not null)?.Tradition;
            case "Item":
                return Guid.TryParse(key, out var id) && viewer.Index.ById.TryGetValue(id, out var entry) && viewer.CanSee(entry) && viewer.CanOpen(entry) ? entry.Name : null;
            default:
                return null;
        }
    }

    /// <inheritdoc />
    public void Move(IReadOnlyDictionary<Guid, Guid> ids)
    {
        if (ids.Count == 0 || !Directory.Exists(_folder))
        {
            return;
        }

        lock (_lock)
        {
            foreach (var file in Directory.EnumerateFiles(_folder, "*.json"))
            {
                var text = File.ReadAllText(file);

                // The IDs are in several places, and nothing else in the file looks like one of them
                var changed = GuidRegex().Replace(text, m => Guid.TryParse(m.Value, out var id) && ids.TryGetValue(id, out var newId)
                    ? newId.ToString(m.Value.Contains('-', StringComparison.Ordinal) ? "D" : "N")
                    : m.Value);
                if (changed != text)
                {
                    File.WriteAllText(file + ".tmp", changed);
                    File.Move(file + ".tmp", file, true);
                }
            }
        }
    }

    [GeneratedRegex("[0-9a-fA-F]{32}|[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}")]
    private static partial Regex GuidRegex();

    private string GetFile(Guid userId) => Path.Combine(_folder, userId.ToString("N") + ".json");

    private MemoryUserData Load(Guid userId)
    {
        var file = GetFile(userId);
        if (!File.Exists(file))
        {
            return new();
        }

        try
        {
            return JsonSerializer.Deserialize<MemoryUserData>(File.ReadAllBytes(file), _json) ?? new();
        }
        catch (JsonException ex)
        {
            // Keep it, what someone has hidden may still be readable in there
            _logger.LogError(ex, "Memories: {File} is damaged and was set aside", file);
            File.Move(file, file + ".damaged", true);
            return new();
        }
    }

    private void Save(Guid userId, MemoryUserData data)
    {
        Directory.CreateDirectory(_folder);
        var file = GetFile(userId);
        File.WriteAllBytes(file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(data, _json));
        File.Move(file + ".tmp", file, true);
    }

    private sealed class Hidden(List<HiddenMemoryDto> hidden)
    {
        private readonly HashSet<(string, string)> _keys = hidden.Select(h => (h.Type, h.Key)).ToHashSet();

        public bool Has(string type, string key) => _keys.Contains((type, key));

        public bool HasEvent(MemoryEvent item) => Has("Event", item.Key);

        public bool HasEntry(Entry entry)
            => _keys.Count > 0
                && ((entry.Folder.Event is { } item && HasEvent(item))
                    || (entry.IsExact && Has("Date", GetKey(entry.When)))
                    || Has("Item", entry.Id.ToString("N")));
    }

    private sealed record Access(MemoryIndex Index, uint UserVersion, DateTime End, ConcurrentDictionary<MemoryIndex.MemoryFolder, bool> Folders);

    /// <summary>What a user can open right now.</summary>
    private sealed class Viewer(MemoryService service, MemoryIndex index, User user)
    {
        private readonly Dictionary<MemoryIndex.MemoryFolder, bool> _folders = new(ReferenceEqualityComparer.Instance);
        private readonly ConcurrentDictionary<MemoryIndex.MemoryFolder, bool> _access = service.GetAccess(index, user);
        private HashSet<Guid>? _favorites;

        public MemoryIndex Index => index;

        public User User => user;

        /// <summary>Gets a value indicating whether files count that are on a drive that is not connected.</summary>
        public bool IncludeOffline { get; init; }

        public bool IsFavorite(Entry entry)
        {
            _favorites ??= service._libraryManager.GetItemList(new InternalItemsQuery(user)
            {
                IncludeItemTypes = [BaseItemKind.Photo, BaseItemKind.Video],
                IsFavorite = true,
                Recursive = true,
                DtoOptions = new DtoOptions(false) { EnableImages = false }
            }).Select(i => i.Id).ToHashSet();
            return _favorites.Contains(entry.Id);
        }

        /// <summary>A quick check of the folder. Before anything is shown, <see cref="CanOpen"/> checks the file itself.</summary>
        public bool CanSee(Entry entry)
        {
            if (!_folders.TryGetValue(entry.Folder, out var canSee))
            {
                canSee = (IncludeOffline || Directory.Exists(entry.Folder.Path))
                    && _access.GetOrAdd(entry.Folder, f => f.Samples.Take(3).Any(CanOpenItem));
                _folders[entry.Folder] = canSee;
            }

            return canSee;
        }

        public bool CanOpen(Entry entry) => CanOpenItem(entry.Id);

        public List<Entry> Filter(IEnumerable<Entry> entries, Hidden hidden)
            => entries.Where(e => !hidden.HasEntry(e) && CanSee(e)).ToList();

        private bool CanOpenItem(Guid id) => service._libraryManager.GetItemById(id) is { } item && item.IsVisibleStandalone(user);
    }
}
