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
    private const int QuestionsPerRound = 5;
    private const int MaxPoints = 10;
    private const int MinPoints = 1;
    private const int PointsPerStage = 1;
    private const int PointsPerHelp = 2;
    private const int ClosePoints = 3;
    private const int PointsPerVisit = 2;
    private const int CloseDays = 31;
    private const int CloseMonths = 3;
    private const int LastStage = 4;
    private const int MaxSeen = 3000;
    private const int MaxMissed = 200;

    /// <summary>A missed question comes back after this many days.</summary>
    private const int DaysToAgain = 3;

    /// <inheritdoc />
    public MemoryGameDto GetGame(User user, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return new(string.Empty, false, 0, 0, 0, []);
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
    public MemoryGameDto? Guess(User user, int number, MemoryGuessDto guess, string? key)
    {
        ArgumentNullException.ThrowIfNull(guess);
        return Change(user, number, key, (_, _, question) =>
        {
            if (question.Order is { } right)
            {
                if (guess.Order is not { } order || !order.Order().SequenceEqual(Enumerable.Range(0, right.Count)))
                {
                    return null;
                }

                var count = right.Zip(order).Count(p => p.First == p.Second);
                var isRight = count == right.Count;
                return question with { Result = new(isRight ? MaxPoints : count * PointsPerVisit, isRight ? question.CorrectOption : -1) { Order = [.. order] } };
            }

            if (guess.Option < 0 || guess.Option >= question.GetOptionCount() || guess.Option == question.Dropped)
            {
                return null;
            }

            return question with { Result = new(GetPoints(question, guess), guess.Option) };
        });
    }

    /// <inheritdoc />
    public MemoryGameDto? HelpGuess(User user, int number, MemoryHelpKind help, string? key)
        => Change(user, number, key, (game, round, question)
            => (help == MemoryHelpKind.Drop ? question.Dropped is not null : question.Peek is not null) ? question : game.Help(round, question, help));

    /// <inheritdoc />
    public ImageProcessingOptions? GetGamePhotoOptions(User user, int number, int photo, string? key)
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
            if (number < 0 || number >= questions.Count || !IsSame(questions[number], key))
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
    private MemoryGameDto? Change(User user, int number, string? key, Func<Game, Round, Question, Question?> change)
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

            // A guess for a question that is gone, for example from another device, changes nothing
            if (round.Questions[number].Result is null && IsSame(round.Questions[number], key))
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
                    if (result.Points == 0 && question is { IsAgain: false, IsFinale: false })
                    {
                        // One for each event, or it would come back several times
                        data.Missed.RemoveAll(m => m.Question.EventKey is not null && m.Question.EventKey == question.EventKey);
                        data.Missed.Add(new(today, question));
                        data.Missed.RemoveRange(0, Math.Max(0, data.Missed.Count - MaxMissed));
                    }
                }

                round = game.Continue(round);
                if (data.LastPlayed != today && Game.IsDone(round))
                {
                    data.Streak = data.LastPlayed == GetKey(DateTime.Today.AddDays(-1)) ? data.Streak + 1 : 1;
                    data.LastPlayed = today;
                }

                Save(user.Id, data);
            }

            return game.Describe(round);
        }
    }

    /// <summary>Gets a text that is different for each question, but says nothing about it.</summary>
    private static string GetQuestionKey(Question question)
        => GetGameNumber(question.Kind + string.Concat(question.ItemIds) + question.EventKey + question.IsFinale).ToString("x16", CultureInfo.InvariantCulture);

    private static bool IsSame(Question question, string? key) => string.IsNullOrEmpty(key) || key == GetQuestionKey(question);

    private static int GetPoints(Question question, MemoryGuessDto guess)
    {
        if (guess.Option == question.CorrectOption)
        {
            var stage = question.Kind == MemoryQuestionKind.Zoomed ? Math.Clamp(guess.Stage, 0, LastStage) : 0;
            var helps = (question.Dropped is null ? 0 : 1) + (question.Peek is null ? 0 : 1);
            return Math.Max(MinPoints, MaxPoints - (stage * PointsPerStage) - (helps * PointsPerHelp));
        }

        if (question.Kind is not (MemoryQuestionKind.Day or MemoryQuestionKind.When or MemoryQuestionKind.Once))
        {
            return 0;
        }

        var chosen = ParseDate(question.Options![guess.Option]);
        var right = ParseDate(question.Options[question.CorrectOption]);
        var isClose = question.Kind == MemoryQuestionKind.Day
            ? Math.Abs((chosen - right).Days) <= CloseDays
            : Math.Abs(GetMonthIndex(chosen) - GetMonthIndex(right)) <= CloseMonths;
        return isClose ? ClosePoints : 0;
    }

    private static DateTime ParseDate(string text)
        => DateTime.ParseExact(text, text.Length == 7 ? "yyyy-MM" : "yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static int GetMonthIndex(DateTime date) => (date.Year * 12) + date.Month - 1;

    private static string GetMonthKey(int index) => new DateTime(index / 12, (index % 12) + 1, 1).ToString("yyyy-MM", CultureInfo.InvariantCulture);

    /// <summary>A number that looks random. Texts that are nearly the same get numbers that are far apart.</summary>
    private static ulong GetGameNumber(string text)
    {
        var hash = 14695981039346656037;
        foreach (var value in text)
        {
            hash = (hash ^ value) * 1099511628211;
        }

        hash = (hash ^ (hash >> 33)) * 0xff51afd7ed558ccd;
        hash = (hash ^ (hash >> 33)) * 0xc4ceb9fe1a85ec53;
        return hash ^ (hash >> 33);
    }

    /// <summary>The round of a user.</summary>
    private sealed partial class Game
    {
        private readonly MemoryService _service;
        private readonly Viewer _viewer;
        private readonly MemoryUserData _data;
        private readonly Hidden _hidden;
        private readonly Dictionary<string, List<Entry>> _events;
        private readonly int _monthCount;
        private List<MemoryEvent>? _allEvents;

        public Game(MemoryService service, Viewer viewer, MemoryUserData data)
        {
            _service = service;
            _viewer = viewer;
            _data = data;
            _hidden = new Hidden(data.Hidden);
            _events = viewer
                .Filter(
                    viewer.Index.ById.Values.Where(e => e is { IsVideo: false, IsOff: false }
                        && e.Folder.Event is { IsCollection: false, Title: not null }
                        && !viewer.Index.Copies.Contains(e.Id)
                        && !MemoryFolderParser.IsForwarded(e.Name)),
                    _hidden)
                .GroupBy(e => e.Folder.Event!.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
            _monthCount = _events.Values.Select(e => e[0].Folder.Event!.MonthIndex).Distinct().Count();
        }

        /// <summary>Gets the photos that the page may load.</summary>
        public static IReadOnlyList<Guid> GetPhotos(Question question) => question.Peek is { } peek ? [.. question.ItemIds, peek] : question.ItemIds;

        public static bool IsDone(Round round) => round.Questions.Count >= round.Count && round.Questions.TrueForAll(q => q.Result is not null);

        /// <summary>Gets the open round. Once it is done, another one starts when the user goes on or on the next day. Questions that the user can't open any more are replaced.</summary>
        public Round Open(bool isNew)
        {
            var today = GetKey(DateTime.Today);
            var round = _data.Game;
            if (round is null || (IsDone(round) && (isNew || round.Day != today || (round.Questions.Count == 0 && _monthCount >= MinOptions))))
            {
                round = Start(today);
                Save(round);
            }

            var isChanged = false;
            for (var i = 0; i < round.Questions.Count; i++)
            {
                if (round.Questions[i].Result is null && !IsUsable(round.Questions[i]))
                {
                    isChanged = true;
                    round.Questions.RemoveAt(i);
                    if (Compose(round, i) is { } other)
                    {
                        round.Questions.Insert(i, other);
                    }
                    else
                    {
                        round = round with { Count = round.Count - 1 };
                        i--;
                    }
                }
            }

            if (isChanged)
            {
                Save(round);
            }

            return Continue(round);
        }

        /// <summary>Adds the last question to a round of an older version, which only had the others at the start.</summary>
        public Round Continue(Round round)
        {
            if (round.Questions.Count >= round.Count || !round.Questions.TrueForAll(q => q.Result is not null))
            {
                return round;
            }

            if (Compose(round, round.Questions.Count) is { } last)
            {
                round.Questions.Add(last);
            }
            else
            {
                round = round with { Count = round.Questions.Count };
            }

            Save(round);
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
                Math.Max(round.Count, round.Questions.Count),
                round.Questions.Select((q, i) => new MemoryQuestionDto(
                    GetQuestionKey(q),
                    q.Kind,
                    GetPhotos(q).Count,
                    q.Lead,
                    GetSubject(q),
                    (int)(GetGameNumber(round.Id + "wording" + i) % 3) + 1,
                    q.Options?.ConvertAll(o => GetOption(q.Kind, o)),
                    GetVisitOptions(q),
                    q.Dropped,
                    q.Result is null ? Enum.GetValues<MemoryHelpKind>().Where(h => Help(round, q, h) is not null).ToList() : [],
                    q.IsFinale,
                    q.IsAgain,
                    q.Result is null ? null : GetAnswer(q, q.Result))).ToList());
        }

        /// <summary>Gets the question with this help, or null if there is none.</summary>
        public Question? Help(Round round, Question question, MemoryHelpKind help)
        {
            if (help == MemoryHelpKind.Drop)
            {
                var count = question.GetOptionCount();
                return question.Order is not null || count <= MinOptions || round.Questions.Any(q => q.Dropped is not null) ? null : question with
                {
                    Dropped = Enumerable.Range(0, count)
                        .Where(i => i != question.CorrectOption)
                        .MinBy(i => GetGameNumber(FormattableString.Invariant($"{round.Id}{question.Kind}{i}")))
                };
            }

            // Another photo would tell the time of this one
            if (question.ItemIds.Count != 1
                || question.Kind is MemoryQuestionKind.Time or MemoryQuestionKind.TripDay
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

        private void Save(Round round)
        {
            _data.Game = round;
            _service.Save(_viewer.User.Id, _data);
        }

        private MemoryAnswerDto GetAnswer(Question question, MemoryUserData.Result result)
        {
            var isRight = result.Option == question.CorrectOption;
            var chosen = !isRight && question.Kind is MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed && _events.TryGetValue(question.Options![result.Option], out var other)
                ? GetMonthKey(other[0].Folder.Event!.MonthIndex)
                : null;
            var photo = _viewer.Index.ById.GetValueOrDefault(question.GetAnswerPhoto());
            var item = question.Kind is MemoryQuestionKind.Visit or MemoryQuestionKind.FirstVisit or MemoryQuestionKind.Visits or MemoryQuestionKind.Odd or MemoryQuestionKind.OddYear ? null : photo?.Folder.Event;
            var visits = item is null || item.Visit is not null ? [] : GetVisits(item);
            var number = item is null ? 0 : visits.IndexOf(item) + 1;
            return new(
                result.Points,
                result.Option,
                question.CorrectOption,
                question.ItemIds.ConvertAll(GetStory),
                isRight ? null : chosen,
                question.Order is null && photo is not null && IsSafe(photo) && IsThisWeek(photo.When, out var years) ? years : null,
                number > 0 ? number : null,
                number > 0 ? visits.Count : null,
                result.Order,
                question.Order);
        }

        private static bool IsThisWeek(DateTime when, out int years)
        {
            years = DateTime.Today.Year - when.Year;
            return years > 0 && Math.Abs((when.Date.AddYears(years) - DateTime.Today).Days) <= 3;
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
            return new(item?.Title, GetKey(entry.When), (entry.IsExact && !IsOtherZone(entry)) || entry.Folder.Event?.Day is not null, [id, .. others.Take(MaxItems - 1)]);
        }

        // Titles of folders the user can't open any more stay private, also in an answered question
        private string? GetSubject(Question question)
        {
            if (question.Year is { } year)
            {
                return year.ToString(CultureInfo.InvariantCulture);
            }

            if (question.Kind is MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed or MemoryQuestionKind.When or MemoryQuestionKind.First or MemoryQuestionKind.Latest or MemoryQuestionKind.SameTrip
                || question.EventKey is null
                || !_events.TryGetValue(question.EventKey, out var entries))
            {
                return null;
            }

            var title = entries[0].Folder.Event!.Title!;
            return question.Place is null ? title : MemoryFolderParser.GetPlaceName(title, question.Place);
        }

        /// <summary>The visits with their numbers. With several places, each has its name.</summary>
        private List<MemoryOptionDto>? GetVisitOptions(Question question)
            => question.Visits?.ConvertAll(v => new MemoryOptionDto(
                Title: question.Place is not null ? null : _events.TryGetValue(v.EventKey, out var entries) ? MemoryFolderParser.GetPlaceName(entries[0].Folder.Event!.Title!, v.Place) : "?",
                Visit: v.Number));

        private MemoryOptionDto GetOption(MemoryQuestionKind kind, string option)
            => kind switch
            {
                MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed or MemoryQuestionKind.Between => new(Title: option.Length == 0 ? null : _events.TryGetValue(option, out var entries) ? entries[0].Folder.Event!.Title : "?"),
                MemoryQuestionKind.Time => new(Hour: int.Parse(option, CultureInfo.InvariantCulture)),
                MemoryQuestionKind.TripDay => new(Day: int.Parse(option, CultureInfo.InvariantCulture)),
                MemoryQuestionKind.Visit when option.StartsWith('#') => new(Visit: int.Parse(option.AsSpan(1), CultureInfo.InvariantCulture)),
                _ => new(Date: option)
            };

        private bool IsUsable(Question question)
            => GetPhotos(question).All(id => _viewer.Index.ById.TryGetValue(id, out var entry) && _viewer.Filter([entry], _hidden).Count > 0 && _viewer.CanOpen(entry))
                && (question.EventKey is null || _events.ContainsKey(question.EventKey))
                && (question.Kind is not (MemoryQuestionKind.Trip or MemoryQuestionKind.Zoomed or MemoryQuestionKind.Between) || question.Options!.TrueForAll(o => o.Length == 0 || _events.ContainsKey(o)))
                && IsStillRight(question);

        /// <summary>The date of a photo can change after a while, for example with a new folder name.</summary>
        private bool IsStillRight(Question question)
        {
            var photo = _viewer.Index.ById[question.ItemIds[0]];
            return question.Kind switch
            {
                // Questions from an earlier version were not as careful
                MemoryQuestionKind.Time => IsTimeSafe(photo),
                MemoryQuestionKind.Visit => IsSafe(photo),
                MemoryQuestionKind.Visits => question.ItemIds.TrueForAll(id => IsSafe(_viewer.Index.ById[id]))
                    && question.Visits!.TrueForAll(v => _events.TryGetValue(v.EventKey, out var entries) && GetNumberedVisits(entries[0].Folder.Event!).Exists(n => n.Number == v.Number && n.Items.Exists(e => e.Key == v.EventKey))),
                MemoryQuestionKind.First or MemoryQuestionKind.Latest or MemoryQuestionKind.FirstVisit or MemoryQuestionKind.OddYear => question.ItemIds.TrueForAll(id => IsSafe(_viewer.Index.ById[id])),
                MemoryQuestionKind.When => question.Options![question.CorrectOption] == GetMonthKey(GetMonthIndex(photo.When)),
                MemoryQuestionKind.Once => question.Options![question.CorrectOption] == GetMonthKey(photo.Folder.Event!.MonthIndex),
                MemoryQuestionKind.Year => question.Options![question.CorrectOption] == photo.Folder.Event!.Year.ToString(CultureInfo.InvariantCulture),
                MemoryQuestionKind.Day => IsTimeSafe(photo) && question.Options![question.CorrectOption] == GetKey(photo.When),
                _ => true
            };
        }

        private bool IsPhotoUsable(Entry entry)
            => _viewer.CanOpen(entry) && _service._libraryManager.GetItemById(entry.Id) is { } photo && _service.GetCoverOptions(photo) is not null;
    }
}
