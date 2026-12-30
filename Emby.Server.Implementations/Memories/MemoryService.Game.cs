using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Jellyfin.Database.Implementations.Entities;
using MediaBrowser.Controller.Drawing;
using MediaBrowser.Controller.Memories;
using MediaBrowser.Model.Drawing;
using Entry = Emby.Server.Implementations.Memories.MemoryIndex.Entry;
using Question = Emby.Server.Implementations.Memories.MemoryUserData.Question;
using Round = Emby.Server.Implementations.Memories.MemoryUserData.Round;

namespace Emby.Server.Implementations.Memories;

/// <content>The guessing game. Photos, titles and wrong answers only come from what the user can open.</content>
public sealed partial class MemoryService
{
    private const int OptionCount = 4;
    private const int MaxPoints = 1000;
    private const int PointsPerMonth = 75;
    private const int PointsPerStage = 150;
    private const int LastStage = 4;

    private static readonly MemoryQuestionKind[] _questions =
    [
        MemoryQuestionKind.Trip, MemoryQuestionKind.When, MemoryQuestionKind.Zoomed, MemoryQuestionKind.When, MemoryQuestionKind.Trip
    ];

    /// <inheritdoc />
    public MemoryGameDto GetGame(User user, bool isExtra, bool isNew)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return new(string.Empty, false, 0, null, null, []);
        }

        lock (_lock)
        {
            var data = Load(user.Id);
            var game = new Game(this, new Viewer(this, index, user), data);
            return game.Describe(game.Open(isExtra, isNew));
        }
    }

    /// <inheritdoc />
    public MemoryGameDto? Guess(User user, bool isExtra, int number, MemoryGuessDto guess)
    {
        ArgumentNullException.ThrowIfNull(user);
        ArgumentNullException.ThrowIfNull(guess);
        if (_index is not { } index)
        {
            return null;
        }

        lock (_lock)
        {
            var data = Load(user.Id);
            var game = new Game(this, new Viewer(this, index, user), data);
            var round = game.Open(isExtra, false);
            if (number < 0 || number >= round.Questions.Count)
            {
                return null;
            }

            var question = round.Questions[number];
            if (question.Result is null)
            {
                if (GetPoints(question, index.ById[question.ItemId], guess) is not { } points)
                {
                    return null;
                }

                round.Questions[number] = question with { Result = new(points, question.Options is null ? null : guess.Option, question.Options is null ? guess.Month : null) };
                var today = GetKey(DateTime.Today);
                if (!isExtra && data.LastPlayed != today && round.Questions.All(q => q.Result is not null))
                {
                    data.Streak = data.LastPlayed == GetKey(DateTime.Today.AddDays(-1)) ? data.Streak + 1 : 1;
                    data.LastPlayed = today;
                }

                Save(user.Id, data);
            }

            return game.Describe(round);
        }
    }

    /// <inheritdoc />
    public ImageProcessingOptions? GetGamePhotoOptions(User user, bool isExtra, int number)
    {
        ArgumentNullException.ThrowIfNull(user);
        if (_index is not { } index)
        {
            return null;
        }

        Guid id;
        lock (_lock)
        {
            var data = Load(user.Id);
            var viewer = new Viewer(this, index, user);
            var questions = new Game(this, viewer, data).Open(isExtra, false).Questions;
            if (number < 0 || number >= questions.Count || !index.ById.TryGetValue(questions[number].ItemId, out var entry) || !viewer.CanSee(entry) || !viewer.CanOpen(entry))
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

    private static int? GetPoints(Question question, Entry entry, MemoryGuessDto guess)
    {
        if (question.Options is { } options)
        {
            if (guess.Option is not { } option || option < 0 || option >= options.Count)
            {
                return null;
            }

            var stage = question.Kind == MemoryQuestionKind.Zoomed ? Math.Clamp(guess.Stage, 0, LastStage) : 0;
            return options[option] == question.EventKey ? MaxPoints - (stage * PointsPerStage) : 0;
        }

        return DateTime.TryParseExact(guess.Month, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month)
            ? Math.Max(0, MaxPoints - (PointsPerMonth * Math.Abs(GetMonthIndex(month) - GetMonthIndex(entry.When))))
            : null;
    }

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

        /// <summary>Gets a round, or makes it. Questions that the user can't open any more are replaced.</summary>
        public Round Open(bool isExtra, bool isNew)
        {
            var today = GetKey(DateTime.Today);
            var round = isExtra ? _data.ExtraGame : _data.Games.GetValueOrDefault(today);
            var isChanged = false;
            if (round is null || isNew || (round.Questions.Count == 0 && _months.Count > 2))
            {
                round = new(isExtra ? "extra-" + Guid.NewGuid().ToString("N") : today, []);
                isChanged = true;
                foreach (var kind in _questions)
                {
                    if (Ask(kind, round) is { } question)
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
                    if (Ask(question.Kind, round) is { } other)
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
                if (isExtra)
                {
                    _data.ExtraGame = round;
                }
                else
                {
                    _data.Games[today] = round;
                }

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
                _months.Count == 0 ? null : GetMonthKey(_months.Keys.Min()),
                _months.Count == 0 ? null : GetMonthKey(_months.Keys.Max()),
                round.Questions.ConvertAll(q => new MemoryQuestionDto(q.Kind, q.Options?.ConvertAll(GetTitle), q.Result is null ? null : GetAnswer(q))));
        }

        private MemoryAnswerDto GetAnswer(Question question)
        {
            var result = question.Result!;
            int? correct = question.Options is null ? null : question.Options.IndexOf(question.EventKey!);
            if (!_viewer.Index.ById.TryGetValue(question.ItemId, out var entry) || !_viewer.CanSee(entry) || !_viewer.CanOpen(entry))
            {
                return new(result.Points, result.Option, correct, result.Month, null, null, false, []);
            }

            var others = entry.Folder.Event is { IsCollection: false } item
                ? Pick(_viewer.Filter(_viewer.Index.ByEvent[item.Key], _hidden), MaxItems, _viewer).Where(e => e != entry).Select(e => e.Id)
                : [];
            return new(
                result.Points,
                result.Option,
                correct,
                result.Month,
                entry.Folder.Event is { IsCollection: false } ? entry.Folder.Event.Title : null,
                GetKey(entry.When),
                entry.IsExact || entry.Folder.Event?.Day is not null,
                [entry.Id, .. others.Take(MaxItems - 1)]);
        }

        // Titles of folders the user can't open any more stay private, also in an answered question
        private string GetTitle(string key) => _events.TryGetValue(key, out var entries) ? entries[0].Folder.Event!.Title! : "?";

        private bool IsUsable(Question question)
            => _viewer.Index.ById.TryGetValue(question.ItemId, out var entry)
                && _viewer.Filter([entry], _hidden).Count > 0
                && _viewer.CanOpen(entry)
                && (question.Options is null || question.Options.All(_events.ContainsKey));

        /// <summary>Finds a photo that was not in the game lately, from an event that is not in this round.</summary>
        private Question? Ask(MemoryQuestionKind kind, Round round)
        {
            var used = _data.Games.Values.Append(_data.ExtraGame).OfType<Round>().Append(round).SelectMany(r => r.Questions).Select(q => q.ItemId).ToHashSet();
            var usedFolders = round.Questions.Select(q => _viewer.Index.ById.GetValueOrDefault(q.ItemId)).OfType<Entry>().Select(GetGroup).ToHashSet(StringComparer.Ordinal);
            var seed = round.Id + round.Questions.Count + kind;
            uint GetOrder(string key) => GetNumber(_viewer.User.Id, default, seed + key);

            if (kind == MemoryQuestionKind.When)
            {
                // Without a few months to choose from there is nothing to guess
                return _months.Count < 3 ? null : _months
                    .OrderBy(m => GetOrder(m.Key.ToString(CultureInfo.InvariantCulture)))
                    .Select(m => FindPhoto(m.Value.Where(e => !usedFolders.Contains(GetGroup(e))).ToList()) ?? FindPhoto(m.Value))
                    .Where(e => e is not null)
                    .Select(e => new Question(kind, e!.Id, null, null, null))
                    .FirstOrDefault();
            }

            foreach (var (key, entries) in _events.OrderBy(e => usedFolders.Contains(e.Key)).ThenBy(e => GetOrder(e.Key)))
            {
                var item = entries[0].Folder.Event!;
                List<MemoryEvent> options = [item];

                // Wrong answers from the same time of the year look alike
                foreach (var other in _events.Values
                    .Select(e => e[0].Folder.Event!)
                    .OrderBy(e => GetSeasonDistance(e.Month, item.Month) / 2)
                    .ThenBy(e => GetOrder(e.Key)))
                {
                    if (options.Count < OptionCount && options.TrueForAll(o => !IsAlike(o, other)))
                    {
                        options.Add(other);
                    }
                }

                if (options.Count == OptionCount && FindPhoto(entries) is { } photo)
                {
                    return new(kind, photo.Id, key, options.Select(o => o.Key).OrderBy(k => GetOrder("option" + k)).ToList(), null);
                }
            }

            return null;

            Entry? FindPhoto(List<Entry> entries)
                => entries
                    .OrderBy(e => used.Contains(e.Id))
                    .ThenBy(e => GetOrder(e.Id.ToString("N")))
                    .Take(20)
                    .FirstOrDefault(e => _viewer.CanOpen(e) && _service._libraryManager.GetItemById(e.Id) is { } photo && _service.GetCoverOptions(photo) is not null);
        }

        private static string GetGroup(Entry entry) => entry.Folder.Event is { IsCollection: false } item ? item.Key : entry.Folder.Path;

        private static int GetSeasonDistance(int a, int b) => Math.Min(Math.Abs(a - b), 12 - Math.Abs(a - b));

        // Two visits to one place are both right, or neither
        private static bool IsAlike(MemoryEvent a, MemoryEvent b)
            => string.Equals(a.Title, b.Title, StringComparison.OrdinalIgnoreCase)
                || a.Places.Intersect(b.Places, StringComparer.OrdinalIgnoreCase).Any()
                || (a.TraditionKey is not null && a.TraditionKey == b.TraditionKey);
    }
}
