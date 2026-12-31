using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MediaBrowser.Controller.Memories;
using Entry = Emby.Server.Implementations.Memories.MemoryIndex.Entry;
using Question = Emby.Server.Implementations.Memories.MemoryUserData.Question;
using Round = Emby.Server.Implementations.Memories.MemoryUserData.Round;

namespace Emby.Server.Implementations.Memories;

/// <content>The questions of the guessing game. If it isn't certain that exactly one option is right, a question is not asked.</content>
public sealed partial class MemoryService
{
    private enum Feel
    {
        Title,
        Calendar,
        Compare
    }

    private sealed partial class Game
    {
        private const int MaxCalendar = 2;

        /// <summary>Nobody knows the exact day after a longer time.</summary>
        private const int MaxDayYears = 5;

        /// <summary>So many months are between the photos when the order is the question.</summary>
        private const int OrderMonths = 4;

        /// <summary>Titles as long as this fit next to "Before".</summary>
        private const int ShortTitle = 26;

        /// <summary>
        /// How often each kind comes, what it feels like, and which kinds are too much alike for one round.
        /// Simulated weeks of play led to the weights.
        /// </summary>
        private static readonly Dictionary<MemoryQuestionKind, (int Weight, Feel Feel, int Group)> _kinds = new()
        {
            [MemoryQuestionKind.Trip] = (9, Feel.Title, 0),
            [MemoryQuestionKind.Zoomed] = (7, Feel.Title, 1),
            [MemoryQuestionKind.Find] = (13, Feel.Compare, 2),
            [MemoryQuestionKind.SameTrip] = (12, Feel.Compare, 3),
            [MemoryQuestionKind.Odd] = (10, Feel.Compare, 3),
            [MemoryQuestionKind.OddYear] = (4, Feel.Compare, 3),
            [MemoryQuestionKind.First] = (5, Feel.Compare, 4),
            [MemoryQuestionKind.Latest] = (6, Feel.Compare, 4),
            [MemoryQuestionKind.FirstVisit] = (2, Feel.Compare, 5),
            [MemoryQuestionKind.Visits] = (12, Feel.Compare, 5),
            [MemoryQuestionKind.Visit] = (5, Feel.Calendar, 5),
            [MemoryQuestionKind.Year] = (7, Feel.Calendar, 6),
            [MemoryQuestionKind.When] = (5, Feel.Calendar, 6),
            [MemoryQuestionKind.Once] = (3, Feel.Calendar, 6),
            [MemoryQuestionKind.Day] = (3, Feel.Calendar, 7),
            [MemoryQuestionKind.TripDay] = (3, Feel.Calendar, 8),
            [MemoryQuestionKind.Time] = (6, Feel.Calendar, 9),
            [MemoryQuestionKind.Between] = (4, Feel.Calendar, 10)
        };

        /// <summary>
        /// Distances between the options. Each has another one in the same season and one close by, so the season alone is not enough.
        /// The right one can be at any place, and the pattern around it looks the same.
        /// </summary>
        private static readonly int[][] _monthPatterns = [[0, 3, 12, 15], [0, 2, 12, 14]];

        /// <summary>In weeks, so that all options are the same day of the week.</summary>
        private static readonly int[][] _weekPatterns = [[0, 3, 7, 12], [0, 2, 5, 12], [0, 4, 9, 12]];

        private Round Start(string today)
        {
            var round = new Round(Guid.NewGuid().ToString("N"), today, []) { Count = QuestionsPerRound };
            if (_monthCount < MinOptions)
            {
                return round with { Count = 0 };
            }

            // A missed question comes back in every second round at most, and not as the first one
            var again = _data.HadAgain ? null : AskAgain(round.Id);
            var place = 1 + (int)(GetGameNumber(round.Id + "again") % (QuestionsPerRound - 2));
            _data.HadAgain = again is not null;
            for (var i = 0; i < QuestionsPerRound - 1; i++)
            {
                if ((again is not null && i == place ? again : Compose(round, i, i < place ? again : null)) is { } question)
                {
                    round.Questions.Add(question);
                }
            }

            return round.Questions.Count == QuestionsPerRound - 1 ? round : round with { Count = round.Questions.Count };
        }

        /// <summary>Finds a question for a place in the round. The rules get looser until there is one.</summary>
        private Question? Compose(Round round, int number, Question? later = null)
        {
            var others = later is null ? round.Questions : [.. round.Questions, later];
            var before = number > 0 && number <= round.Questions.Count ? _kinds[round.Questions[number - 1].Kind].Feel : (Feel?)null;
            var after = number < round.Questions.Count ? _kinds[round.Questions[number].Kind].Feel : (Feel?)null;
            var seed = FormattableString.Invariant($"{Guid.NewGuid():N}{number}");
            var kinds = _kinds.OrderBy(k => -Math.Log((GetGameNumber(seed + k.Key) + 1.0) / ulong.MaxValue) / k.Value.Weight).ToList();
            for (var level = 0; level < 4; level++)
            {
                foreach (var (kind, (_, feel, group)) in kinds)
                {
                    // The finale compares photos too, so the question before it has one photo
                    var isFine = level >= 2
                        || (feel != before
                            && feel != after
                            && !(feel == Feel.Compare && number == QuestionsPerRound - 2)
                            && !(feel == Feel.Calendar && others.Count(q => _kinds[q.Kind].Feel == Feel.Calendar) >= MaxCalendar)
                            && others.TrueForAll(q => _kinds[q.Kind].Group != group));
                    if (isFine
                        && (level >= 3 || others.TrueForAll(q => q.Kind != kind))
                        && new Asker(this, others, seed + kind, level == 0).Ask(kind) is { } question)
                    {
                        return question;
                    }
                }
            }

            return null;
        }

        /// <summary>The last question is about the photos of the others. Looking at the answers pays off, also for someone who wasn't there.</summary>
        private Question? AskFinale(Round round)
        {
            if (round.Questions.Count != OptionCount)
            {
                return null;
            }

            var photos = round.Questions.Select(q => _viewer.Index.ById.GetValueOrDefault(q.GetAnswerPhoto())).OfType<Entry>().Distinct().ToList();
            if (photos.Count != OptionCount || !photos.TrueForAll(p => _viewer.Filter([p], _hidden).Count > 0 && IsPhotoUsable(p)))
            {
                return null;
            }

            var seed = round.Id + "finale";
            photos = [.. photos.OrderBy(p => GetGameNumber(seed + p.Id))];
            var used = round.Questions.Select(q => _kinds[q.Kind].Group).ToHashSet();
            foreach (var kind in new[] { MemoryQuestionKind.First, MemoryQuestionKind.Latest, MemoryQuestionKind.Find }
                .OrderBy(k => used.Contains(_kinds[k].Group))
                .ThenBy(k => k == MemoryQuestionKind.Find && round.Questions.Exists(q => _kinds[q.Kind].Feel == Feel.Title))
                .ThenBy(k => GetGameNumber(seed + k)))
            {
                var question = kind == MemoryQuestionKind.Find
                    ? AskFind(photos, photos.OrderBy(p => GetGameNumber(seed + "title" + p.Id)))
                    : AskOrder(kind, photos, OrderMonths - 1);
                if (question is not null)
                {
                    return question with { IsFinale = true };
                }
            }

            return null;
        }

        /// <summary>Finds a question that the user missed some days ago. It comes back once.</summary>
        private Question? AskAgain(string seed)
        {
            var last = GetKey(DateTime.Today.AddDays(-DaysToAgain));
            if (_data.Missed.FindLast(m => string.CompareOrdinal(m.Day, last) <= 0 && IsUsable(m.Question)) is not { } missed)
            {
                return null;
            }

            _data.Missed.Remove(missed);
            var question = missed.Question with { Result = null, Dropped = null, Peek = null, IsAgain = true };

            if (question.Order is not null)
            {
                return question;
            }

            // Dates stay in order, others move so that the place of the right one is no help
            if (question.Options is null)
            {
                var right = question.GetAnswerPhoto();
                List<Guid> photos = [.. question.ItemIds.Take(question.Lead), .. question.ItemIds.Skip(question.Lead).OrderBy(id => GetGameNumber(seed + id))];
                return question with { ItemIds = photos, CorrectOption = photos.LastIndexOf(right) - question.Lead };
            }

            if (question.Kind is MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed)
            {
                List<string> options = [.. question.Options.OrderBy(o => GetGameNumber(seed + o))];
                return question with { Options = options, CorrectOption = options.IndexOf(question.Options[question.CorrectOption]) };
            }

            return question;
        }

        /// <summary>Whether a date is good enough to be the answer: the photo and its folder say the same.</summary>
        private static bool IsSafe(Entry entry)
            => entry.IsExact
                && entry.Folder.Event is { } item
                && GetMonthIndex(entry.When) == item.MonthIndex
                && (item.Day is not { } day || Math.Abs(entry.When.Day - day) <= 1);

        /// <summary>Whether the time of the day is good enough. Names of some phones have it for another time zone.</summary>
        private bool IsTimeSafe(Entry entry)
            => IsSafe(entry)
                && entry.When.TimeOfDay != TimeSpan.Zero
                && !_viewer.Index.Facts[entry.Folder.Event!.Key].NightFolders.Contains(entry.Folder)
                && !IsOtherZone(entry);

        /// <summary>Whether the date is only from a file name of a phone that writes it in another time zone. The day can be the next one.</summary>
        private static bool IsOtherZone(Entry entry)
            => entry.Name.StartsWith("PXL_", StringComparison.OrdinalIgnoreCase) && entry.When == MemoryFolderParser.GetFileNameDate(entry.Name);

        /// <summary>Whether someone who knows the event can recognize it by its title. The title must not say when it was.</summary>
        private bool IsClear(MemoryEvent item)
            => !MemoryFolderParser.HasDate(item.Title!) && (item.TraditionKey is not null || _viewer.Index.Facts[item.Key].Names.Count > 0);

        /// <summary>Whether two events can be mixed up, so that a photo of one could be right for the other as well.</summary>
        private bool IsClash(MemoryEvent a, MemoryEvent b)
        {
            if (a.Key == b.Key
                || IsAlike(a, b)
                || a.Places.Any(p => b.Places.Any(q => IsWithin(p, q) || IsWithin(q, p)))
                || (a.TraditionKey?.StartsWith("birthday", StringComparison.Ordinal) == true && b.TraditionKey?.StartsWith("birthday", StringComparison.Ordinal) == true))
            {
                return true;
            }

            var first = _viewer.Index.Facts[a.Key];
            var second = _viewer.Index.Facts[b.Key];
            return first.Names.Intersect(second.Names, StringComparer.Ordinal).Any()
                || (first.Start is null || second.Start is null
                    ? Math.Abs(a.MonthIndex - b.MonthIndex) <= 1
                    : first.Start <= second.End!.Value.AddDays(2) && second.Start <= first.End!.Value.AddDays(2));
        }

        /// <summary>
        /// Gets whether the user went there once. Hidden visits, videos and drives that are not connected count too.
        /// A festival comes back every year, and a title with a date gives the answer away.
        /// </summary>
        private bool IsOnlyVisit(MemoryEvent item)
        {
            _allEvents ??= GetAllEvents();
            var names = _viewer.Index.Facts[item.Key].Names;
            return item.Visit is null
                && item.TraditionKey is null
                && IsClear(item)
                && _allEvents.TrueForAll(e => e.Key == item.Key
                    || !(IsAlike(e, item)
                        || e.Places.Any(p => item.Places.Any(q => IsWithin(p, q) || IsWithin(q, p)))
                        || _viewer.Index.Facts[e.Key].Names.Intersect(names, StringComparer.Ordinal).Any()))
                && !_viewer.Index.Places.Values.Any(p => p.Any(e => e.Key == item.Key) && p.Any(e => e.Key != item.Key && _allEvents.Contains(e)));
        }

        private List<MemoryEvent> GetAllEvents()
        {
            var viewer = new Viewer(_service, _viewer.Index, _viewer.User) { IncludeOffline = true };
            return [.. _viewer.Index.ByEvent.Values.Where(e => e.Any(viewer.CanSee)).Select(e => e[0].Folder.Event!)];
        }

        /// <summary>Gets all visits to the place of an event in their order. There are none if the user can't see all of them or if their numbers don't fit.</summary>
        private List<MemoryEvent> GetVisits(MemoryEvent item)
        {
            if (GetPlace(item) is not { } place || !_viewer.Index.Places.TryGetValue(place, out var all))
            {
                return [];
            }

            var visits = all.OrderBy(e => e.MonthIndex).ToList();
            return visits.Count >= MinOptions
                && visits.TrueForAll(e => _events.ContainsKey(e.Key) && e.Places.Count == 1)
                && visits.Zip(visits.Skip(1)).All(p => p.Second.MonthIndex - p.First.MonthIndex >= 2)
                && visits.Index().All(v => v.Item.Visit is not { } number || number == v.Index + 1)
                    ? visits
                    : [];
        }

        /// <summary>
        /// Gets all visits to the place of an event with their numbers, also those from drives that are not connected.
        /// Folders from the same days are one visit. There are none if the user may not see all of them or if the numbers in the titles don't fit.
        /// </summary>
        private List<(int Number, List<MemoryEvent> Items)> GetNumberedVisits(MemoryEvent item)
        {
            _allEvents ??= GetAllEvents();
            if (GetPlace(item) is not { } place || !_viewer.Index.Places.TryGetValue(place, out var all) || !all.All(_allEvents.Contains))
            {
                return [];
            }

            // A festival or a party there was a visit too, so nobody knows the numbers
            var words = place.Split(' ');
            if (_allEvents.Exists(e => e.Title is { } title && !all.Contains(e) && words.All(w => MemoryFolderParser.HasWord(title, w))))
            {
                return [];
            }

            var visits = new List<List<MemoryEvent>>();
            foreach (var next in all.OrderBy(e => e.MonthIndex))
            {
                if (visits.Count == 0 || visits[^1][0].MonthIndex != next.MonthIndex)
                {
                    visits.Add([next]);
                    continue;
                }

                // Two folders of one month are one visit only if the photos say so
                var first = _viewer.Index.Facts[visits[^1][0].Key];
                var second = _viewer.Index.Facts[next.Key];
                if (first.Start is null || second.Start is null || first.Start > second.End!.Value.AddDays(2) || second.Start > first.End!.Value.AddDays(2))
                {
                    return [];
                }

                visits[^1].Add(next);
            }

            // Titles can start with the second visit, if there are no photos of the first one
            var starts = visits.Index().SelectMany(v => v.Item.Where(e => e.Visit is not null).Select(e => e.Visit!.Value - v.Index)).Distinct().ToList();
            var start = starts.Count == 0 ? 1 : starts[0];
            return visits.Count < 2 || starts.Count > 1 || start < 1 ? [] : visits.Index().Select(v => (v.Index + start, v.Item)).ToList();
        }

        private string? GetPlace(MemoryEvent item)
            => item.Places.Count == 1 ? _viewer.Index.Places.Keys.FirstOrDefault(k => item.Places[0] == k || item.Places[0].StartsWith(k + ' ', StringComparison.Ordinal)) : null;

        private Question? AskFind(List<Entry> photos, IEnumerable<Entry> choices)
        {
            var items = photos.ConvertAll(p => p.Folder.Event!);
            if (items.Exists(e => e.Title is null) || !AreDifferent(items))
            {
                return null;
            }

            return choices.FirstOrDefault(p => IsClear(p.Folder.Event!)) is not { } right ? null : new(MemoryQuestionKind.Find, photos.ConvertAll(p => p.Id))
            {
                EventKey = right.Folder.Event!.Key,
                CorrectOption = photos.IndexOf(right)
            };
        }

        private Question? AskOrder(MemoryQuestionKind kind, List<Entry> photos, int distance)
        {
            var months = photos.ConvertAll(p => GetMonthIndex(p.When));
            if (photos.Count < MinOptions || !photos.TrueForAll(IsSafe) || months.Order().Zip(months.Order().Skip(1)).Any(p => p.Second - p.First < distance))
            {
                return null;
            }

            return new(kind, photos.ConvertAll(p => p.Id)) { CorrectOption = months.IndexOf(kind == MemoryQuestionKind.First ? months.Min() : months.Max()) };
        }

        private bool AreDifferent(List<MemoryEvent> items)
            => items.Index().All(a => items.Skip(a.Index + 1).All(b => !IsClash(a.Item, b)));

        private static Question? WithOptions(Question question, IEnumerable<string> options, string right)
        {
            var list = options.ToList();
            return list.Count < MinOptions || !list.Contains(right) ? null : question with { Options = list, CorrectOption = list.IndexOf(right) };
        }

        private static bool IsWithin(string place, string other) => place.StartsWith(other + ' ', StringComparison.OrdinalIgnoreCase);

        private static int GetSeasonDistance(int a, int b) => Math.Min(Math.Abs(a - b), 12 - Math.Abs(a - b));

        // Two visits to one place are both right, or neither
        private static bool IsAlike(MemoryEvent a, MemoryEvent b)
            => string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase)
                || a.Places.Intersect(b.Places, StringComparer.OrdinalIgnoreCase).Any()
                || (a.TraditionKey is not null && a.TraditionKey == b.TraditionKey);

        /// <summary>Makes one question.</summary>
        private sealed class Asker
        {
            private readonly Game _game;
            private readonly string _seed;
            private readonly Dictionary<Guid, int> _seen;
            private readonly List<(string Key, List<Entry> Entries, MemoryEvent Item)> _choices;

            /// <param name="game">The game.</param>
            /// <param name="others">The other questions of the round.</param>
            /// <param name="seed">What the choices depend on.</param>
            /// <param name="isStrict">Whether to leave out all events that are in the round already.</param>
            public Asker(Game game, List<Question> others, string seed, bool isStrict)
            {
                _game = game;
                _seed = seed;

                // Events that never were in the game come first, then those from the longest time ago
                _seen = game._data.Seen.Concat(others.SelectMany(q => q.ItemIds)).Distinct().Index().ToDictionary(p => p.Item, p => p.Index + 1);
                var latest = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (var (id, order) in _seen)
                {
                    if (game._viewer.Index.ById.TryGetValue(id, out var entry) && entry.Folder.Event is { } item)
                    {
                        latest[item.Key] = Math.Max(order, latest.GetValueOrDefault(item.Key));
                    }
                }

                var used = others
                    .SelectMany(q => GetPhotos(q)
                        .Select(id => game._viewer.Index.ById.GetValueOrDefault(id)?.Folder.Event?.Key)
                        .Append(q.EventKey)
                        .Concat(q.Kind is MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed or MemoryQuestionKind.Between ? q.Options! : []))
                    .Where(k => k is not null && game._events.ContainsKey(k))
                    .Select(k => game._events[k!][0].Folder.Event!)
                    .Distinct()
                    .ToList();
                _choices = game._events
                    .Select(e => (e.Key, Entries: e.Value, Item: e.Value[0].Folder.Event!))
                    .Where(e => !isStrict || used.TrueForAll(u => !game.IsClash(u, e.Item)))
                    .OrderBy(e => used.Contains(e.Item))
                    .ThenBy(e => latest.GetValueOrDefault(e.Key) / 10)
                    .ThenBy(e => GetOrder(e.Key))
                    .ToList();
            }

            public Question? Ask(MemoryQuestionKind kind)
                => kind switch
                {
                    MemoryQuestionKind.When => AskWhen(),
                    MemoryQuestionKind.Once => AskOnce(),
                    MemoryQuestionKind.Year => AskYear(),
                    MemoryQuestionKind.Day => AskDay(),
                    MemoryQuestionKind.TripDay => AskTripDay(),
                    MemoryQuestionKind.Time => AskTime(),
                    MemoryQuestionKind.Visit => AskVisit(),
                    MemoryQuestionKind.FirstVisit => AskFirstVisit(),
                    MemoryQuestionKind.Visits => AskVisits(),
                    MemoryQuestionKind.Between => AskBetween(),
                    MemoryQuestionKind.Odd => AskOdd(),
                    MemoryQuestionKind.OddYear => AskOddYear(),
                    MemoryQuestionKind.SameTrip => AskSameTrip(),
                    MemoryQuestionKind.Find => AskFind(),
                    MemoryQuestionKind.First or MemoryQuestionKind.Latest => AskOrder(kind),
                    _ => AskTrip(kind)
                };

            private Question? AskWhen()
            {
                foreach (var (_, entries, item) in _choices.Where(e => IsOldEnough(e.Item)))
                {
                    if (FindPhoto(entries.Where(IsSafe)) is { } photo)
                    {
                        return WithOptions(new(MemoryQuestionKind.When, [photo.Id]), GetMonthOptions(item.MonthIndex), GetMonthKey(item.MonthIndex));
                    }
                }

                return null;
            }

            // The title is in the question, so there may be only one right month
            private Question? AskOnce()
            {
                foreach (var (key, entries, item) in _choices.Where(e => IsOldEnough(e.Item)))
                {
                    if (_game.IsOnlyVisit(item) && FindPhoto(entries.Where(IsSafe)) is { } photo)
                    {
                        return WithOptions(new(MemoryQuestionKind.Once, [photo.Id]) { EventKey = key }, GetMonthOptions(item.MonthIndex), GetMonthKey(item.MonthIndex));
                    }
                }

                return null;
            }

            private Question? AskYear()
            {
                foreach (var (key, entries, item) in _choices)
                {
                    // A second birthday, or the turn of the year, says too much or too little
                    var isFestival = item.TraditionKey is not null
                        && item.TraditionKey != "newyear"
                        && !item.TraditionKey.StartsWith("birthday", StringComparison.Ordinal)
                        && !item.Title!.Any(char.IsDigit)
                        && !MemoryFolderParser.HasDate(item.Title!);
                    if ((!isFestival && !_game.IsOnlyVisit(item)) || FindPhoto(entries.Where(IsSafe)) is not { } photo)
                    {
                        continue;
                    }

                    // Always the same groups of four years, or the years around the right one would tell which one it is
                    var latest = _game._events.Values.Max(e => e[0].Folder.Event!.Year);
                    var start = latest - (((latest - item.Year) / OptionCount) * OptionCount) - OptionCount + 1;
                    return WithOptions(
                        new(MemoryQuestionKind.Year, [photo.Id]) { EventKey = key },
                        Enumerable.Range(start, OptionCount).Select(y => y.ToString(CultureInfo.InvariantCulture)),
                        item.Year.ToString(CultureInfo.InvariantCulture));
                }

                return null;
            }

            private Question? AskDay()
            {
                foreach (var (key, entries, item) in _choices.Where(e => e.Item.TraditionKey is null && !MemoryFolderParser.HasDate(e.Item.Title!)))
                {
                    if (FindPhoto(entries.Where(e => _game.IsTimeSafe(e) && e.When.Date.AddDays(12 * 7) <= DateTime.Today && e.When >= DateTime.Today.AddYears(-MaxDayYears))) is not { } photo)
                    {
                        continue;
                    }

                    // No other day of the trip
                    var right = photo.When.Date;
                    var trip = entries.Select(e => e.When.Date).ToHashSet();
                    trip.Remove(right);
                    foreach (var pattern in GetPatterns(_weekPatterns))
                    {
                        var days = pattern.Select(n => right.AddDays(7 * n)).ToList();
                        if (!days.Exists(trip.Contains))
                        {
                            return WithOptions(new(MemoryQuestionKind.Day, [photo.Id]) { EventKey = key }, days.Select(GetKey), GetKey(right));
                        }
                    }
                }

                return null;
            }

            private Question? AskTripDay()
            {
                foreach (var (key, entries, item) in _choices.Where(e => e.Item.Day is null && !e.Item.Title!.Contains("day", StringComparison.OrdinalIgnoreCase)))
                {
                    var exact = entries.Where(_game.IsTimeSafe).ToList();
                    var days = exact.GroupBy(e => e.When.Date).OrderBy(g => g.Key).ToList();
                    if (days.Count is < MinOptions or > 10
                        || (days[^1].Key - days[0].Key).Days != days.Count - 1
                        || days.Exists(d => d.Count() < 3)
                        || _game._viewer.Index.ByEvent[key].Any(e => e.IsExact && e.When.Date < days[0].Key)
                        || IsSplit(exact, item))
                    {
                        continue;
                    }

                    // The options come first and then the day, so that each of them is right just as often
                    var count = Math.Min(OptionCount, days.Count);
                    var start = 1 + (int)(GetOrder("start") % (ulong)(days.Count - count + 1));
                    var photo = Enumerable.Range(start, count)
                        .OrderBy(n => GetOrder(FormattableString.Invariant($"day{n}")))
                        .Select(n => FindPhoto(days[n - 1].Where(e => e.When.Hour is >= 7 and <= 21)))
                        .FirstOrDefault(p => p is not null);
                    if (photo is null)
                    {
                        continue;
                    }

                    var right = (photo.When.Date - days[0].Key).Days + 1;
                    return WithOptions(
                        new(MemoryQuestionKind.TripDay, [photo.Id]) { EventKey = key },
                        Enumerable.Range(start, count).Select(n => n.ToString(CultureInfo.InvariantCulture)),
                        right.ToString(CultureInfo.InvariantCulture));
                }

                return null;
            }

            /// <summary>Whether another folder has a part of the trip, or a camera had a wrong date. Then the first day is not certain.</summary>
            private bool IsSplit(List<Entry> exact, MemoryEvent item)
            {
                var folders = exact.GroupBy(e => e.Folder).Select(g => (Count: g.Count(), Start: g.Min(e => e.When.Date), End: g.Max(e => e.When.Date))).ToList();
                var largest = folders.MaxBy(f => f.Count);
                return folders.Exists(f => f.Start > largest.End || f.End < largest.Start)
                    || _game._viewer.Index.Events.Any(e => e.Key != item.Key && Math.Abs(e.MonthIndex - item.MonthIndex) <= 1 && _game.IsClash(e, item));
            }

            private Question? AskTime()
            {
                // The time of the day comes first, because most photos are from around noon
                foreach (var slot in Enumerable.Range(0, OptionCount).OrderBy(s => GetOrder(FormattableString.Invariant($"slot{s}"))))
                {
                    var from = 6 + (slot * 4);
                    foreach (var (key, entries, item) in _choices)
                    {
                        if (MemoryFolderParser.HasTime(item.Title!)
                            || FindPhoto(entries.Where(e => e.When.Hour >= from && e.When.Hour < from + 4 && _game.IsTimeSafe(e))) is not { } photo)
                        {
                            continue;
                        }

                        var right = photo.When.Hour;
                        return WithOptions(
                            new(MemoryQuestionKind.Time, [photo.Id]) { EventKey = key },
                            Enumerable.Range(0, OptionCount).Select(i => (right + (4 * (i - slot))).ToString(CultureInfo.InvariantCulture)),
                            right.ToString(CultureInfo.InvariantCulture));
                    }
                }

                return null;
            }

            private Question? AskVisit()
            {
                foreach (var (key, entries, item) in _choices)
                {
                    if (item.Places.Count != 1 || FindPhoto(entries.Where(IsSafe)) is not { } photo)
                    {
                        continue;
                    }

                    var place = _game.GetPlace(item) ?? item.Places[0];
                    // The visits go by their month if there are enough of them
                    var all = _game._viewer.Index.Places.GetValueOrDefault(place, []);
                    var months = all.Where(e => _game._events.ContainsKey(e.Key)).Select(e => e.MonthIndex).Distinct().ToList();
                    if (months.Count < 2)
                    {
                        continue;
                    }

                    var chosen = months.Where(m => m != item.MonthIndex)
                        .OrderBy(m => GetOrder(FormattableString.Invariant($"month{m}")))
                        .Take(OptionCount - 1)
                        .Append(item.MonthIndex)
                        .ToList();
                    if (chosen.Count < MinOptions)
                    {
                        // Each of the two gets a month without a visit at the same distance, so that none stands out
                        var distance = new[] { -12, -5, -3, 3, 5, 12 }
                            .OrderBy(n => GetOrder(FormattableString.Invariant($"other{n}")))
                            .FirstOrDefault(n => chosen.TrueForAll(c => c + n <= GetMonthIndex(DateTime.Today) && all.All(e => Math.Abs(e.MonthIndex - c - n) > 1)));
                        if (distance == 0)
                        {
                            continue;
                        }

                        chosen.AddRange(chosen.ConvertAll(c => c + distance));
                    }

                    if (WithOptions(new(MemoryQuestionKind.Visit, [photo.Id]) { EventKey = key, Place = place }, chosen.Order().Select(GetMonthKey), GetMonthKey(item.MonthIndex)) is { } question)
                    {
                        return question;
                    }
                }

                return null;
            }

            private Question? AskFirstVisit()
            {
                foreach (var (key, _, item) in _choices)
                {
                    var visits = _game.GetVisits(item);
                    if (visits.Count < MinOptions)
                    {
                        continue;
                    }

                    // Any of the visits, because the first one ever would always be the answer
                    var photos = visits
                        .OrderBy(v => GetOrder("visit" + v.Key))
                        .Take(OptionCount)
                        .Select(v => FindPhoto(_game._events[v.Key].Where(IsSafe)))
                        .OfType<Entry>()
                        .ToList();
                    if (_game.AskOrder(MemoryQuestionKind.First, photos, 2) is { } question)
                    {
                        return question with { Kind = MemoryQuestionKind.FirstVisit, EventKey = key, Place = _game.GetPlace(item) };
                    }
                }

                return null;
            }

            private Question? AskVisits()
            {
                (string Place, List<(int Number, Entry Photo)> Visits)? half = null;
                var known = new HashSet<string>(StringComparer.Ordinal);
                foreach (var (_, _, item) in _choices)
                {
                    if (_game.GetPlace(item) is not { } place || !known.Add(place) || (half is { } other && _game.IsClash(other.Visits[0].Photo.Folder.Event!, item)))
                    {
                        continue;
                    }

                    var visits = GetVisitPhotos(item, half?.Visits[0].Photo);
                    if (half is null && visits.Count >= MinOptions)
                    {
                        return CreateVisits([.. visits.Take(OptionCount).Select(v => (place, v.Number, v.Photo))], place);
                    }

                    if (visits.Count < 2)
                    {
                        continue;
                    }

                    // Two visits alone are too easy, so another place joins in
                    if (half is not { } first)
                    {
                        half = (place, visits);
                        continue;
                    }

                    return CreateVisits([.. first.Visits.Select(v => (first.Place, v.Number, v.Photo)), .. visits.Take(2).Select(v => (place, v.Number, v.Photo))], null);
                }

                return null;
            }

            /// <summary>Gets one photo of each visit in a random order. Visits together with another place are left out, because the photo could be from there.</summary>
            private List<(int Number, Entry Photo)> GetVisitPhotos(MemoryEvent item, Entry? similar)
            {
                var result = new List<(int Number, Entry Photo)>();
                foreach (var (number, items) in _game.GetNumberedVisits(item).OrderBy(v => GetOrder(FormattableString.Invariant($"visit{v.Number}"))))
                {
                    var entries = items.Where(e => e.Places.Count == 1 && _game._events.ContainsKey(e.Key)).SelectMany(e => _game._events[e.Key]).Where(IsSafe);
                    if (FindPhoto(entries, similar ?? result.Select(r => r.Photo).FirstOrDefault()) is { } photo)
                    {
                        result.Add((number, photo));
                    }
                }

                return result;
            }

            private Question CreateVisits(List<(string Place, int Number, Entry Photo)> visits, string? place)
            {
                visits = [.. visits.OrderBy(v => GetOrder("place" + v.Place)).ThenBy(v => v.Number)];
                var photos = Shuffle(visits.ConvertAll(v => v.Photo));
                var order = visits.ConvertAll(v => photos.IndexOf(v.Photo));
                if (order.Index().All(o => o.Item == o.Index))
                {
                    // The photos start in this order, and it must not be the right one already
                    photos = [.. photos.Skip(1), photos[0]];
                    order = visits.ConvertAll(v => photos.IndexOf(v.Photo));
                }

                return new(MemoryQuestionKind.Visits, photos.ConvertAll(p => p.Id))
                {
                    EventKey = place is null ? null : visits[0].Photo.Folder.Event!.Key,
                    Place = place,
                    Visits = visits.ConvertAll(v => new MemoryUserData.VisitSlot(v.Photo.Folder.Event!.Key, v.Place, v.Number)),
                    Order = order,
                    CorrectOption = (int)(GetOrder("shown") % (ulong)photos.Count)
                };
            }

            private Question? AskBetween()
            {
                var once = _choices.Where(e => _game.IsOnlyVisit(e.Item)).ToList();
                var place = (int)(GetOrder("place") % MinOptions);
                var anchors = once.Select(e => e.Item).Where(e => e.Title!.Length <= ShortTitle).OrderBy(e => GetOrder("anchor" + e.Key)).ToList();

                // The two others come first, and best if any answer is possible with them. Otherwise the time between them says too much
                foreach (var isStrict in new[] { true, false })
                {
                    foreach (var first in anchors.Take(40))
                    {
                        if (anchors.Find(a => a.MonthIndex - first.MonthIndex is >= 6 and <= 24 && !_game.IsClash(a, first)) is not { } second)
                        {
                            continue;
                        }

                        var choices = once.Where(e => !_game.IsClash(e.Item, first) && !_game.IsClash(e.Item, second)).ToLookup(e => GetPosition(e.Item, first, second));
                        if (isStrict && !Enumerable.Range(0, MinOptions).All(choices.Contains))
                        {
                            continue;
                        }

                        foreach (var (key, entries, _) in choices[place])
                        {
                            if (FindPhoto(entries.Where(IsSafe)) is { } photo)
                            {
                                return new(MemoryQuestionKind.Between, [photo.Id]) { EventKey = key, Options = [first.Key, string.Empty, second.Key], CorrectOption = place };
                            }
                        }
                    }
                }

                return null;

                static int GetPosition(MemoryEvent item, MemoryEvent first, MemoryEvent second)
                    => (item.MonthIndex - first.MonthIndex, second.MonthIndex - item.MonthIndex) switch
                    {
                        (<= -2 and >= -24, _) => 0,
                        (>= 2, >= 2) => 1,
                        (_, <= -2 and >= -24) => 2,
                        _ => -1
                    };
            }

            private Question? AskTrip(MemoryQuestionKind kind)
            {
                // The right one and the others are from the same part of the list, or the title that was not in the game for the longest time would be right
                var clear = _choices.Where(e => _game.IsClear(e.Item)).ToList();
                foreach (var count in new[] { Math.Max(15, clear.Count / 3), clear.Count })
                {
                    var part = clear.Take(count).OrderBy(e => GetOrder("trip" + e.Key)).ToList();
                    var keys = part.Select(e => e.Key).ToHashSet(StringComparer.Ordinal);
                    foreach (var (key, entries, item) in part)
                    {
                        List<MemoryEvent> options = [item, .. GetDifferent(item, OptionCount - 1, e => keys.Contains(e.Key))];
                        if (options.Count >= MinOptions && FindPhoto(entries) is { } photo)
                        {
                            return WithOptions(new(kind, [photo.Id]) { EventKey = key }, options.Select(o => o.Key).OrderBy(k => GetOrder("option" + k)), key);
                        }
                    }
                }

                return null;
            }

            private Question? AskFind()
            {
                foreach (var (_, entries, item) in _choices.Where(e => _game.IsClear(e.Item)))
                {
                    if (FindPhoto(entries) is { } photo
                        && FindOthers(photo, item, OptionCount - 1) is { Count: OptionCount - 1 } others
                        && _game.AskFind(Shuffle([photo, .. others]), [photo]) is { } question)
                    {
                        return question;
                    }
                }

                return null;
            }

            private Question? AskOdd()
            {
                foreach (var (key, entries, item) in _choices.Where(e => _game.IsClear(e.Item)))
                {
                    var three = FindSpread(entries, 3);
                    if (three.Count == 3 && FindOthers(three[0], item, 1) is [var odd])
                    {
                        var photos = Shuffle([.. three, odd]);
                        return new(MemoryQuestionKind.Odd, photos.ConvertAll(p => p.Id)) { EventKey = key, CorrectOption = photos.IndexOf(odd) };
                    }
                }

                return null;
            }

            private Question? AskSameTrip()
            {
                foreach (var (key, entries, item) in _choices)
                {
                    // Hours apart, or the same clothes and light would give it away
                    var lead = FindPhoto(entries.Where(e => e.IsExact));
                    var right = lead is null
                        ? null
                        : FindPhoto(entries.Where(e => e.IsExact && e.When.Date != lead.When.Date), lead)
                            ?? FindPhoto(entries.Where(e => e.IsExact && Math.Abs((e.When - lead.When).TotalHours) >= 3), lead);
                    if (right is not null && FindOthers(right, item, MinOptions - 1) is { Count: MinOptions - 1 } others)
                    {
                        var photos = Shuffle([right, .. others]);
                        return new(MemoryQuestionKind.SameTrip, [lead!.Id, .. photos.Select(p => p.Id)]) { EventKey = key, Lead = 1, CorrectOption = photos.IndexOf(right) };
                    }
                }

                return null;
            }

            private Question? AskOddYear()
            {
                // Around the turn of the year nobody knows
                var choices = _choices.Where(e => e.Item.Month is > 1 and < 12).ToList();
                foreach (var year in choices.Select(e => e.Item.Year).Distinct())
                {
                    var same = new List<Entry>();
                    foreach (var (_, entries, item) in choices.Where(e => e.Item.Year == year))
                    {
                        if (same.Count < OptionCount - 1 && same.TrueForAll(p => !_game.IsClash(p.Folder.Event!, item)) && FindPhoto(entries.Where(IsSafe), same.FirstOrDefault()) is { } photo)
                        {
                            same.Add(photo);
                        }
                    }

                    var odd = same.Count < OptionCount - 1 ? null : choices
                        .Where(e => Math.Abs(e.Item.Year - year) is >= 2 and <= 5 && same.TrueForAll(p => !_game.IsClash(p.Folder.Event!, e.Item)))
                        .Select(e => FindPhoto(e.Entries.Where(IsSafe), same[0]))
                        .FirstOrDefault(p => p is not null);
                    if (odd is not null)
                    {
                        var photos = Shuffle([.. same, odd]);
                        return new(MemoryQuestionKind.OddYear, photos.ConvertAll(p => p.Id)) { Year = year, CorrectOption = photos.IndexOf(odd) };
                    }
                }

                return null;
            }

            private Question? AskOrder(MemoryQuestionKind kind)
            {
                foreach (var (_, entries, item) in _choices.Take(20))
                {
                    if (FindPhoto(entries.Where(IsSafe)) is not { } start)
                    {
                        continue;
                    }

                    // Within four years, or the old camera is enough to know
                    List<Entry> photos = [start];
                    foreach (var other in _choices.Where(e => Math.Abs(e.Item.MonthIndex - item.MonthIndex) <= 48))
                    {
                        if (photos.Count < OptionCount
                            && photos.TrueForAll(p => Math.Abs(p.Folder.Event!.MonthIndex - other.Item.MonthIndex) is >= OrderMonths and <= 48 && !_game.IsClash(p.Folder.Event!, other.Item))
                            && FindPhoto(other.Entries.Where(IsSafe), start) is { } photo)
                        {
                            photos.Add(photo);
                        }
                    }

                    if (_game.AskOrder(kind, Shuffle(photos), OrderMonths) is { } question)
                    {
                        return question;
                    }
                }

                return null;
            }

            /// <summary>Gets events that nobody can mix up with this one or with each other. Those from the same time of the year look alike and come first.</summary>
            private List<MemoryEvent> GetDifferent(MemoryEvent item, int count, Func<MemoryEvent, bool> isGood)
            {
                var result = new List<MemoryEvent>();
                foreach (var other in _choices
                    .Select(e => e.Item)
                    .OrderBy(e => GetSeasonDistance(e.Month, item.Month) / 2)
                    .ThenBy(e => GetOrder("similar" + e.Key)))
                {
                    if (result.Count < count && !_game.IsClash(other, item) && result.TrueForAll(r => !_game.IsClash(r, other)) && isGood(other))
                    {
                        result.Add(other);
                    }
                }

                return result;
            }

            /// <summary>Finds photos of other events that could be from this one at first sight.</summary>
            private List<Entry> FindOthers(Entry photo, MemoryEvent item, int count)
                => [.. GetDifferent(item, count + 3, _game.IsClear).Select(e => FindPhoto(_game._events[e.Key], photo)).OfType<Entry>().Take(count)];

            private static bool IsOldEnough(MemoryEvent item) => item.MonthIndex + _monthPatterns.Max(p => p[^1]) <= GetMonthIndex(DateTime.Today);

            private IEnumerable<string> GetMonthOptions(int right) => GetPatterns(_monthPatterns)[0].Select(n => GetMonthKey(right + n));

            /// <summary>Gets the patterns around 0 in a random order, with 0 at every place and in both directions.</summary>
            private List<int[]> GetPatterns(int[][] patterns)
                => [.. patterns
                    .SelectMany(p => new[] { p, [.. p.Reverse().Select(n => p[^1] - n)] })
                    .SelectMany(p => p.Select(right => p.Select(n => n - right).ToArray()))
                    .OrderBy(p => GetOrder("pattern" + string.Join(',', p)))];

            private ulong GetOrder(string key) => GetGameNumber(_seed + key);

            private List<Entry> Shuffle(List<Entry> photos) => [.. photos.OrderBy(p => GetOrder("photo" + p.Id))];

            private Entry? FindPhoto(IEnumerable<Entry> entries, Entry? similar = null) => FindPhotos(entries, similar).FirstOrDefault(_game.IsPhotoUsable);

            /// <summary>Gets a few photos. New ones come first, and those with the shape of another photo, so that it is no hint.</summary>
            private IEnumerable<Entry> FindPhotos(IEnumerable<Entry> entries, Entry? similar)
                => entries
                    .OrderBy(e => similar is not null && e.IsLandscape != similar.IsLandscape)
                    .ThenBy(e => _seen.GetValueOrDefault(e.Id))
                    .ThenBy(e => GetOrder(e.Id.ToString("N")))
                    .Take(20);

            /// <summary>Finds photos that were not taken right after each other, if there are such.</summary>
            private List<Entry> FindSpread(List<Entry> entries, int count)
            {
                var result = new List<Entry>();
                foreach (var minutes in new[] { 30, 0 })
                {
                    foreach (var photo in FindPhotos(entries, entries[0]).ToList())
                    {
                        if (result.Count < count
                            && !result.Contains(photo)
                            && result.TrueForAll(p => Math.Abs((p.When - photo.When).TotalMinutes) >= minutes)
                            && _game.IsPhotoUsable(photo))
                        {
                            result.Add(photo);
                        }
                    }
                }

                return result;
            }
        }
    }
}
