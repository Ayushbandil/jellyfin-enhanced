using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Memories;
using Entry = Emby.Server.Implementations.Memories.MemoryIndex.Entry;
using Question = Emby.Server.Implementations.Memories.MemoryUserData.Question;
using Round = Emby.Server.Implementations.Memories.MemoryUserData.Round;

namespace Emby.Server.Implementations.Memories;

/// <content>The guessing game. Photos, titles and wrong answers only come from what the user can open.</content>
public sealed partial class MemoryService
{
    private const int MinOptions = 3;
    private const int OptionCount = 4;
    private const int MaxPoints = 10;
    private const int MinPoints = 1;
    private const int PointsPerStage = 1;
    private const int PointsPerHelp = 2;
    private const int ClosePoints = 3;
    private const int CloseDays = 31;
    private const int LastStage = 4;
    private const int MaxSeen = 3000;
    private const int MaxMissed = 50;

    /// <summary>Events of the latest photos wait until others had their turn.</summary>
    private const int RecentPhotos = 40;

    /// <summary>A missed question comes back after this many days.</summary>
    private const int DaysToAgain = 3;

    /// <inheritdoc />
    public MemoryGameDto GetGame(User user, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return new(string.Empty, false, 0, 0, []);
        }

        lock (_lock)
        {
            var game = new Game(this, new Viewer(this, index, user), Load(user.Id));
            return game.Describe(game.Open(isNew));
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<MemoryScoreDto> GetScores(User user)
    {
        ArgumentNullException.ThrowIfNull(user);
        lock (_lock)
        {
            return _userManager.GetUsers()
                .Where(u => u.Id.Equals(user.Id) || !u.HasPermission(PermissionKind.IsDisabled))
                .Select(u => new MemoryScoreDto(u.Username, Load(u.Id).Points, u.Id.Equals(user.Id)))
                .Where(s => s.Points > 0 || s.IsMe)
                .OrderByDescending(s => s.Points)
                .ThenBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }

    /// <inheritdoc />
    public MemoryGameDto? Guess(User user, int number, MemoryGuessDto guess)
    {
        ArgumentNullException.ThrowIfNull(guess);
        return Change(user, number, (game, round, question) =>
        {
            var count = question.Options?.Count ?? question.ItemIds.Count;
            if (guess.Option < 0 || guess.Option >= count || guess.Option == question.Dropped)
            {
                return null;
            }

            if (question.Kind == MemoryQuestionKind.Door)
            {
                return game.Ask(Enum.Parse<MemoryQuestionKind>(question.Options![guess.Option]), round, number);
            }

            return question with { Result = new(GetPoints(question, guess), guess.Option) };
        });
    }

    /// <inheritdoc />
    public MemoryGameDto? HelpGuess(User user, int number, MemoryHelpKind help)
        => Change(user, number, (game, round, question) => game.Help(round, question, help));

    /// <inheritdoc />
    public ImageProcessingOptions? GetGamePhotoOptions(User user, int number, int photo)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return null;
        }

        Guid id;
        lock (_lock)
        {
            var viewer = new Viewer(this, index, user);
            var questions = new Game(this, viewer, Load(user.Id)).Open(false).Questions;
            if (number < 0 || number >= questions.Count)
            {
                return null;
            }

            var ids = Game.GetPhotos(questions[number]);
            if (photo < 0 || photo >= ids.Count || !index.ById.TryGetValue(ids[photo], out var entry) || !viewer.CanSee(entry) || !viewer.CanOpen(entry))
            {
                return null;
            }

            id = entry.Id;
        }

        var options = _libraryManager.GetItemById(id) is { } item ? GetCoverOptions(item) : null;
        if (options is not null)
        {
            // The whole photo, large enough to zoom in
            (options.FillWidth, options.FillHeight, options.MaxWidth, options.MaxHeight) = (null, null, 1920, 1920);
        }

        return options;
    }

    /// <summary>Changes a question that has no answer yet. Others stay as they are.</summary>
    private MemoryGameDto? Change(User user, int number, Func<Game, Round, Question, Question?> change)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return null;
        }

        lock (_lock)
        {
            var data = Load(user.Id);
            var game = new Game(this, new Viewer(this, index, user), data);
            var round = game.Open(false);
            if (number < 0 || number >= round.Questions.Count)
            {
                return null;
            }

            if (round.Questions[number].Result is null)
            {
                if (change(game, round, round.Questions[number]) is not { } question)
                {
                    return null;
                }

                round.Questions[number] = question;
                var today = GetKey(DateTime.Today);
                if (question.Result is { } result)
                {
                    data.Points += result.Points;
                    data.Seen.RemoveAll(question.ItemIds.Contains);
                    data.Seen.AddRange(question.ItemIds);
                    data.Seen.RemoveRange(0, Math.Max(0, data.Seen.Count - MaxSeen));
                    if (result.Points == 0 && !question.IsAgain)
                    {
                        data.Missed.Add(new(today, question));
                        data.Missed.RemoveRange(0, Math.Max(0, data.Missed.Count - MaxMissed));
                    }
                }

                if (data.LastPlayed != today && round.Questions.All(q => q.Result is not null))
                {
                    data.Streak = data.LastPlayed == GetKey(DateTime.Today.AddDays(-1)) ? data.Streak + 1 : 1;
                    data.LastPlayed = today;
                }

                Save(user.Id, data);
            }

            return game.Describe(round);
        }
    }

    private static int GetPoints(Question question, MemoryGuessDto guess)
    {
        if (guess.Option == question.CorrectOption)
        {
            var stage = question.Kind == MemoryQuestionKind.Zoomed ? Math.Clamp(guess.Stage, 0, LastStage) : 0;
            var helps = (question.Dropped is null ? 0 : 1) + (question.Peek is null ? 0 : 1);
            return Math.Max(MinPoints, MaxPoints - (stage * PointsPerStage) - (helps * PointsPerHelp));
        }

        return question.Kind is MemoryQuestionKind.Day or MemoryQuestionKind.When or MemoryQuestionKind.Once
            && Math.Abs((ParseDate(question.Options![guess.Option]) - ParseDate(question.Options[question.CorrectOption])).Days) <= CloseDays
                ? ClosePoints
                : 0;
    }

    private static DateTime ParseDate(string text)
        => DateTime.ParseExact(text, text.Length == 7 ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int GetMonthIndex(DateTime date) => (date.Year * 12) + date.Month - 1;

    private static string GetMonthKey(int index) => new DateTime(index / 12, (index % 12) + 1, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    private sealed class Game
    {
        private readonly MemoryService _service;
        private readonly Viewer _viewer;
        private readonly MemoryUserData _data;
        private readonly Hidden _hidden;
        private readonly Dictionary<string, List<Entry>> _events;
        private readonly Dictionary<int, List<Entry>> _months;
        private List<MemoryEvent>? _allEvents;

        public Game(MemoryService service, Viewer viewer, MemoryUserData data)
        {
            _service = service;
            _viewer = viewer;
            _data = data;
            _hidden = new Hidden(data.Hidden);
            var photos = viewer.Filter(viewer.Index.ById.Values.Where(e => !e.IsVideo), _hidden);
            _months = photos.GroupBy(e => GetMonthIndex(e.When)).ToDictionary(g => g.Key, g => g.ToList());
            _events = photos
                .Where(e => e.Folder.Event is { IsCollection: false, Title: not null })
                .GroupBy(e => e.Folder.Event!.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        }

        /// <summary>Gets the photos that the page may load.</summary>
        public static IReadOnlyList<Guid> GetPhotos(Question question) => question.Peek is { } peek ? [.. question.ItemIds, peek] : question.ItemIds;

        /// <summary>Gets the open round. Once it is done, another one starts when the user goes on or on the next day. Questions that the user can't open any more are replaced.</summary>
        public Round Open(bool isNew)
        {
            var today = GetKey(DateTime.Today);
            var round = _data.Game;
            var isChanged = false;
            var isDone = round?.Questions.TrueForAll(q => q.Result is not null) == true;
            if (round is null || (isDone && (isNew || round.Day != today || (round.Questions.Count == 0 && _months.Count >= MinOptions))))
            {
                round = new(Guid.NewGuid().ToString("N"), today, []);
                isChanged = true;
                foreach (var kind in GetKinds(round.Id))
                {
                    var isFirst = round.Questions.Count == 0;
                    if (((isFirst ? AskAgain() : null) ?? Ask(kind, round, round.Questions.Count)) is { } question)
                    {
                        round.Questions.Add(question);
                    }
                }
            }

            for (var i = 0; i < round.Questions.Count; i++)
            {
                var question = round.Questions[i];
                if (question.Result is null && !IsUsable(question))
                {
                    isChanged = true;
                    if (Ask(question.Kind, round, i) is { } other)
                    {
                        round.Questions[i] = other;
                    }
                    else
                    {
                        round.Questions.RemoveAt(i--);
                    }
                }
            }

            if (isChanged)
            {
                _data.Game = round;
                _service.Save(_viewer.User.Id, _data);
            }

            return round;
        }

        public MemoryGameDto Describe(Round round)
        {
            var isInTime = _data.LastPlayed is not null && string.CompareOrdinal(_data.LastPlayed, GetKey(DateTime.Today.AddDays(-1))) >= 0;
            return new(
                round.Id,
                true,
                isInTime ? _data.Streak : 0,
                _data.Points,
                round.Questions.ConvertAll(q => new MemoryQuestionDto(
                    q.Kind,
                    GetPhotos(q).Count,
                    GetSubject(q),
                    q.Options?.ConvertAll(o => GetOption(q.Kind, o)),
                    q.Dropped,
                    q.Result is null ? Enum.GetValues<MemoryHelpKind>().Where(h => Help(round, q, h) is not null).ToList() : [],
                    q.IsAgain,
                    q.Result is null ? null : new(q.Result.Points, q.Result.Option, q.CorrectOption, q.ItemIds.ConvertAll(GetStory)))));
        }

        /// <summary>Gets the question with this help, or null if there is none.</summary>
        public Question? Help(Round round, Question question, MemoryHelpKind help)
        {
            if (question.Kind == MemoryQuestionKind.Door)
            {
                return null;
            }

            if (help == MemoryHelpKind.Drop)
            {
                var count = question.Options?.Count ?? question.ItemIds.Count;
                return count <= MinOptions || round.Questions.Any(q => q.Dropped is not null) ? null : question with
                {
                    Dropped = Enumerable.Range(0, count)
                        .Where(i => i != question.CorrectOption)
                        .OrderBy(i => GetNumber(_viewer.User.Id, default, round.Id + question.Kind + i))
                        .First()
                };
            }

            if (question.ItemIds.Count != 1
                || question.Kind == MemoryQuestionKind.Time
                || round.Questions.Any(q => q.Peek is not null)
                || !_viewer.Index.ById.TryGetValue(question.ItemIds[0], out var photo)
                || photo.Folder.Event is not { IsCollection: false } item)
            {
                return null;
            }

            // Not the same view again, but the photo that is furthest away in time
            var peek = _events.GetValueOrDefault(item.Key, [])
                .Where(e => e != photo)
                .OrderByDescending(e => Math.Abs((e.When - photo.When).Ticks))
                .Take(5)
                .FirstOrDefault(IsPhotoUsable);
            return peek is null ? null : question with { Peek = peek.Id };
        }

        /// <summary>Finds photos that were not in the game lately, from events that are not in this round.</summary>
        public Question? Ask(MemoryQuestionKind kind, Round round, int number)
        {
            // Photos that never were in the game come first, then those from the longest time ago
            var used = _data.Seen.Concat(round.Questions.SelectMany(q => q.ItemIds)).Distinct().Select((id, i) => (id, i)).ToDictionary(p => p.id, p => p.i + 1);
            var recentGroups = _data.Seen.TakeLast(RecentPhotos).Select(id => _viewer.Index.ById.GetValueOrDefault(id)).OfType<Entry>().Select(GetGroup).ToHashSet(StringComparer.Ordinal);
            var usedGroups = round.Questions.SelectMany(q => q.ItemIds).Select(id => _viewer.Index.ById.GetValueOrDefault(id)).OfType<Entry>().Select(GetGroup).ToHashSet(StringComparer.Ordinal);
            var seed = round.Id + number + kind;
            uint GetOrder(string key) => GetNumber(_viewer.User.Id, default, seed + key);
            var events = _events.OrderBy(e => usedGroups.Contains(e.Key)).ThenBy(e => recentGroups.Contains(e.Key)).ThenBy(e => GetOrder(e.Key)).ToList();

            return kind switch
            {
                MemoryQuestionKind.Door => AskDoor(),
                MemoryQuestionKind.Day => AskDay() ?? AskWhen(),
                MemoryQuestionKind.Visit => AskVisit() ?? AskDay() ?? AskWhen(),
                MemoryQuestionKind.Time => AskTime() ?? AskWhen(),
                MemoryQuestionKind.Once => AskOnce() ?? AskDay() ?? AskWhen(),
                MemoryQuestionKind.Odd => AskOdd() ?? AskFirst() ?? AskWhen(),
                MemoryQuestionKind.First => AskFirst() ?? AskWhen(),
                MemoryQuestionKind.When => AskWhen(),
                _ => AskTrip() ?? AskWhen()
            };

            Question? AskDoor()
            {
                var doors = new[] { AskDay(), AskVisit(), AskTime(), AskOnce(), AskWhen() }.OfType<Question>().Select(q => q.Kind.ToString()).Distinct().OrderBy(GetOrder).Take(MinOptions).ToList();
                return doors.Count < MinOptions ? AskDay() ?? AskWhen() : new(MemoryQuestionKind.Door, []) { Options = doors };
            }

            // With photos of only one or two months there is nothing to guess
            Question? AskWhen()
            {
                if (_months.Count < MinOptions)
                {
                    return null;
                }

                var photo = _months
                    .OrderBy(m => GetOrder(m.Key.ToString(CultureInfo.InvariantCulture)))
                    .Select(m => FindPhoto(m.Value.Where(e => !usedGroups.Contains(GetGroup(e)))) ?? FindPhoto(m.Value))
                    .FirstOrDefault(e => e is not null);
                if (photo is null)
                {
                    return null;
                }

                var right = GetMonthIndex(photo.When);
                return WithOptions(new(MemoryQuestionKind.When, [photo.Id]), GetMonthOptions(right), GetMonthKey(right));
            }

            // The title is in the question, so there may be only one right month
            Question? AskOnce()
            {
                if (_months.Count < MinOptions)
                {
                    return null;
                }

                foreach (var (key, entries) in events)
                {
                    var item = entries[0].Folder.Event!;
                    if (IsOnlyVisit(item) && FindPhoto(entries.Where(e => GetMonthIndex(e.When) == item.MonthIndex)) is { } photo)
                    {
                        return WithOptions(new(MemoryQuestionKind.Once, [photo.Id]) { EventKey = key }, GetMonthOptions(item.MonthIndex), GetMonthKey(item.MonthIndex));
                    }
                }

                return null;
            }

            Question? AskDay()
            {
                if (_months.Count < MinOptions)
                {
                    return null;
                }

                foreach (var (key, entries) in events)
                {
                    if (FindPhoto(entries.Where(e => e.IsExact)) is not { } photo)
                    {
                        continue;
                    }

                    // The same day of the week, so that a weekend does not give it away, and no other day of the trip
                    var right = photo.When.Date;
                    var trip = entries.Select(e => e.When.Date).ToHashSet();
                    var others = GetOthers(
                        [-728, -364, -56, -35, -28, -21, -14, 14, 21, 28, 35, 56, 364, 728],
                        n => right.AddDays(n) <= DateTime.Today && !trip.Contains(right.AddDays(n)));
                    return WithOptions(
                        new(MemoryQuestionKind.Day, [photo.Id]) { EventKey = key },
                        others.Append(0).Order().Select(n => GetKey(right.AddDays(n))),
                        GetKey(right));
                }

                return null;
            }

            Question? AskTime()
            {
                foreach (var (key, entries) in events)
                {
                    if (FindPhoto(entries.Where(e => e.IsExact && e.When.Hour is >= 6 and <= 21)) is not { } photo)
                    {
                        continue;
                    }

                    // Four times with four hours in between, and the right one can be any of them
                    var right = photo.When.Hour;
                    var start = 6 + ((right - 6) % 4);
                    return WithOptions(
                        new(MemoryQuestionKind.Time, [photo.Id]) { EventKey = key },
                        Enumerable.Range(0, OptionCount).Select(i => (start + (4 * i)).ToString(CultureInfo.InvariantCulture)),
                        right.ToString(CultureInfo.InvariantCulture));
                }

                return null;
            }

            Question? AskTrip()
            {
                foreach (var (key, entries) in events)
                {
                    var item = entries[0].Folder.Event!;
                    List<MemoryEvent> options = [item];
                    foreach (var other in GetSimilar(item))
                    {
                        if (options.Count < OptionCount && options.TrueForAll(o => !IsAlike(o, other)))
                        {
                            options.Add(other);
                        }
                    }

                    if (options.Count >= MinOptions && FindPhoto(entries) is { } photo)
                    {
                        return WithOptions(new(kind == MemoryQuestionKind.Zoomed ? kind : MemoryQuestionKind.Trip, [photo.Id]) { EventKey = key }, options.Select(o => o.Key).OrderBy(k => GetOrder("option" + k)), key);
                    }
                }

                return null;
            }

            Question? AskVisit()
            {
                foreach (var (key, entries) in events)
                {
                    var item = entries[0].Folder.Event!;
                    foreach (var place in item.Places.Select(p => _viewer.Index.Places.Keys.FirstOrDefault(k => p == k || p.StartsWith(k + ' ', StringComparison.Ordinal)) ?? p))
                    {
                        List<string> options;
                        string right;
                        if (item.Visit is { } visit)
                        {
                            // The folder name says which visit it was, there may be no photos of the others
                            var first = Math.Max(1, visit - 2);
                            options = [.. Enumerable.Range(first, visit > 2 ? OptionCount : MinOptions).Select(n => FormattableString.Invariant($"#{n}"))];
                            right = FormattableString.Invariant($"#{visit}");
                        }
                        else
                        {
                            // Otherwise the visits go by their month. With only two of them, a month without a visit joins in.
                            var months = _viewer.Index.Places.GetValueOrDefault(place, []).Where(e => _events.ContainsKey(e.Key)).Select(e => e.MonthIndex).ToHashSet();
                            if (months.Count < 2)
                            {
                                continue;
                            }

                            var chosen = months.Where(m => m != item.MonthIndex)
                                .OrderBy(m => GetOrder(m.ToString(CultureInfo.InvariantCulture)))
                                .Take(OptionCount - 1)
                                .Append(item.MonthIndex)
                                .ToList();
                            chosen.AddRange(GetOthers([-12, -5, -3, 3, 5, 12], n => item.MonthIndex + n <= GetMonthIndex(DateTime.Today) && !months.Contains(item.MonthIndex + n))
                                .Take(Math.Max(0, MinOptions - chosen.Count))
                                .Select(n => item.MonthIndex + n));
                            options = [.. chosen.Order().Select(GetMonthKey)];
                            right = GetMonthKey(item.MonthIndex);
                        }

                        if (options.Count >= MinOptions && FindPhoto(entries) is { } photo)
                        {
                            return WithOptions(new(MemoryQuestionKind.Visit, [photo.Id]) { EventKey = key, Place = place }, options, right);
                        }
                    }
                }

                return null;
            }

            Question? AskOdd()
            {
                foreach (var (key, entries) in events)
                {
                    var item = entries[0].Folder.Event!;
                    var three = FindPhotos(entries, 3);
                    var odd = three.Count < 3 ? null : GetSimilar(item).Where(e => !IsAlike(e, item)).Take(10).Select(e => FindPhoto(_events[e.Key])).FirstOrDefault(e => e is not null);
                    if (odd is not null)
                    {
                        var photos = three.Append(odd).OrderBy(e => GetOrder("photo" + e.Id.ToString("N"))).Select(e => e.Id).ToList();
                        return new(MemoryQuestionKind.Odd, photos) { EventKey = key, CorrectOption = photos.IndexOf(odd.Id) };
                    }
                }

                return null;
            }

            Question? AskFirst()
            {
                var photos = new List<Entry>();
                foreach (var (_, entries) in events)
                {
                    if (photos.Count < OptionCount
                        && FindPhoto(entries) is { } photo
                        && photos.TrueForAll(p => Math.Abs(GetMonthIndex(p.When) - GetMonthIndex(photo.When)) > 1))
                    {
                        photos.Add(photo);
                    }
                }

                var ids = photos.OrderBy(e => GetOrder("photo" + e.Id.ToString("N"))).Select(e => e.Id).ToList();
                return photos.Count < MinOptions ? null : new(MemoryQuestionKind.First, ids) { CorrectOption = ids.IndexOf(photos.MinBy(p => p.When)!.Id) };
            }

            // Events from the same time of the year look alike
            IEnumerable<MemoryEvent> GetSimilar(MemoryEvent item)
                => _events.Values
                    .Select(e => e[0].Folder.Event!)
                    .Where(e => e != item)
                    .OrderBy(e => GetSeasonDistance(e.Month, item.Month) / 2)
                    .ThenBy(e => GetOrder("similar" + e.Key));

            IEnumerable<string> GetMonthOptions(int right)
                => GetOthers([-24, -12, -7, -5, -3, -2, 2, 3, 5, 7, 12, 24], n => right + n <= GetMonthIndex(DateTime.Today)).Append(0).Order().Select(n => GetMonthKey(right + n));

            List<int> GetOthers(int[] distances, Func<int, bool> isPossible)
                => [.. distances.Where(isPossible).OrderBy(n => GetOrder("other" + n.ToString(CultureInfo.InvariantCulture))).Take(OptionCount - 1)];

            Entry? FindPhoto(IEnumerable<Entry> entries) => FindPhotos(entries, 1).FirstOrDefault();

            List<Entry> FindPhotos(IEnumerable<Entry> entries, int count)
                => [.. entries.OrderBy(e => used.GetValueOrDefault(e.Id)).ThenBy(e => GetOrder(e.Id.ToString("N"))).Take(20).Where(IsPhotoUsable).Take(count)];
        }

        /// <summary>
        /// Gets whether the user went there once. Hidden visits, videos and drives that are not connected count too.
        /// A festival comes back every year, and a title with a date gives the answer away.
        /// </summary>
        private bool IsOnlyVisit(MemoryEvent item)
        {
            _allEvents ??= GetAllEvents();
            return item.Visit is null
                && item.TraditionKey is null
                && !MemoryFolderParser.HasDate(item.Title!)
                && _allEvents.TrueForAll(e => e.Key == item.Key || !(IsAlike(e, item) || e.Places.Any(p => item.Places.Any(q => IsWithin(p, q) || IsWithin(q, p)))))
                && !_viewer.Index.Places.Values.Any(p => p.Any(e => e.Key == item.Key) && p.Any(e => e.Key != item.Key && _allEvents.Contains(e)));
        }

        private static bool IsWithin(string place, string other) => place.StartsWith(other + ' ', StringComparison.OrdinalIgnoreCase);

        private List<MemoryEvent> GetAllEvents()
        {
            var viewer = new Viewer(_service, _viewer.Index, _viewer.User) { IncludeOffline = true };
            return [.. _viewer.Index.ByEvent.Values.Where(e => e.Any(viewer.CanSee)).Select(e => e[0].Folder.Event!)];
        }

        private static Question? WithOptions(Question question, IEnumerable<string> options, string right)
        {
            var list = options.ToList();
            return list.Count < MinOptions ? null : question with { Options = list, CorrectOption = list.IndexOf(right) };
        }

        /// <summary>An easy start, then photos to compare, a question of the user's choice, a harder one and the zoom as the finale.</summary>
        private MemoryQuestionKind[] GetKinds(string id)
        {
            var number = GetNumber(_viewer.User.Id, default, id);
            MemoryQuestionKind[] harder = [MemoryQuestionKind.Once, MemoryQuestionKind.Visit, MemoryQuestionKind.Day];
            return
            [
                MemoryQuestionKind.Trip,
                number % 2 == 0 ? MemoryQuestionKind.Odd : MemoryQuestionKind.First,
                MemoryQuestionKind.Door,
                harder[(number / 2) % harder.Length],
                MemoryQuestionKind.Zoomed
            ];
        }

        /// <summary>Finds a question that the user missed some days ago. It comes back once.</summary>
        private Question? AskAgain()
        {
            var last = GetKey(DateTime.Today.AddDays(-DaysToAgain));
            if (_data.Missed.Find(m => string.CompareOrdinal(m.Day, last) <= 0 && IsUsable(m.Question)) is not { } missed)
            {
                return null;
            }

            _data.Missed.Remove(missed);
            return missed.Question with { Result = null, Dropped = null, Peek = null, IsAgain = true };
        }

        private MemoryStoryDto GetStory(Guid id)
        {
            if (!_viewer.Index.ById.TryGetValue(id, out var entry) || !_viewer.CanSee(entry) || !_viewer.CanOpen(entry))
            {
                return new(null, null, false, []);
            }

            var item = entry.Folder.Event is { IsCollection: false } own ? own : null;
            var others = item is null
                ? []
                : Pick(_viewer.Filter(_viewer.Index.ByEvent[item.Key], _hidden), MaxItems, _viewer).Where(e => e != entry).Select(e => e.Id);
            return new(item?.Title, GetKey(entry.When), entry.IsExact || entry.Folder.Event?.Day is not null, [id, .. others.Take(MaxItems - 1)]);
        }

        // Titles of folders the user can't open any more stay private, also in an answered question
        private string? GetSubject(Question question)
        {
            if (question.Kind is MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed || question.EventKey is null || !_events.TryGetValue(question.EventKey, out var entries))
            {
                return null;
            }

            var title = entries[0].Folder.Event!.Title!;
            return question.Place is null ? title : MemoryFolderParser.GetPlaceName(title, question.Place);
        }

        private MemoryOptionDto GetOption(MemoryQuestionKind kind, string option)
            => kind switch
            {
                MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed => new(Title: _events.TryGetValue(option, out var entries) ? entries[0].Folder.Event!.Title : "?"),
                MemoryQuestionKind.Time => new(Hour: int.Parse(option, CultureInfo.InvariantCulture)),
                MemoryQuestionKind.Door => new(Door: Enum.Parse<MemoryQuestionKind>(option)),
                MemoryQuestionKind.Visit when option.StartsWith('#') => new(Visit: int.Parse(option.AsSpan(1), CultureInfo.InvariantCulture)),
                _ => new(Date: option)
            };

        private bool IsUsable(Question question)
            => GetPhotos(question).All(id => _viewer.Index.ById.TryGetValue(id, out var entry) && _viewer.Filter([entry], _hidden).Count > 0 && _viewer.CanOpen(entry))
                && (question.EventKey is null || _events.ContainsKey(question.EventKey))
                && (question.Kind is not (MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed) || question.Options!.TrueForAll(_events.ContainsKey));

        private bool IsPhotoUsable(Entry entry)
            => _viewer.CanOpen(entry) && _service._libraryManager.GetItemById(entry.Id) is { } photo && _service.GetCoverOptions(photo) is not null;

        private static string GetGroup(Entry entry) => entry.Folder.Event is { IsCollection: false } item ? item.Key : entry.Folder.Path;

        private static int GetSeasonDistance(int a, int b) => Math.Min(Math.Abs(a - b), 12 - Math.Abs(a - b));

        // Two visits to one place are both right, or neither
        private static bool IsAlike(MemoryEvent a, MemoryEvent b)
            => string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase)
                || a.Places.Intersect(b.Places, StringComparer.OrdinalIgnoreCase).Any()
                || (a.TraditionKey is not null && a.TraditionKey == b.TraditionKey);
    }
}
