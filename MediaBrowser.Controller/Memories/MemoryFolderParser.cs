using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace MediaBrowser.Controller.Memories;

/// <summary>
/// Reads when and what from folder names like "2024-07 Stonefield" or "2013-08-11 Club Treat".
/// </summary>
public static partial class MemoryFolderParser
{
    private static readonly HashSet<string> _mediaWords = new(
        ["photos", "photo", "videos", "video", "gopro", "phone", "drone", "sorted", "dslr", "cam", "camera"],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>After these words a title no longer names the place.</summary>
    private static readonly HashSet<string> _placeEnds = new(
        [
            "trip", "trips", "group", "visit", "camping", "camp", "kayaking", "kayak", "hiking", "hike", "bike", "biking", "cycling", "ski", "skiing", "snowboarding", "rv",
            "np", "nps", "national", "day", "short", "self", "home", "trail", "photoshoot", "collection", "with", "two", "summer", "winter", "fall", "spring",
            .. _mediaWords
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>These words alone are no place that someone goes back to.</summary>
    private static readonly HashSet<string> _notPlaces = new(
        [
            "wedding", "concert", "party", "images", "image", "old", "new", "the", "my", "mt", "mount", "mountain", "lake", "team", "event", "final", "backup", "master", "pre", "post",
            "edited", "all", "birthday", "bday", "news", "fb", "1st", "2nd", "3rd", "san", "st", "national", "golden", "north", "south", "east", "west", "tf", "bachelor", "haunted", "house"
        ],
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Words that say little about an event. Two events that share one of them can still be told apart.</summary>
    private static readonly HashSet<string> _vagueWords = new(
        [
            "misc", "random", "various", "pics", "family", "friends", "fun", "celebration", "celebrations", "dinner", "lunch", "weekend", "road", "park", "beach", "falls",
            "river", "island", "city", "evening", "morning", "night", "long", "last", "from", "and", "for", "baby", "best",
            .. _placeEnds,
            .. _notPlaces
        ],
        StringComparer.OrdinalIgnoreCase);

    private static readonly string[] _ordinals = ["first", "second", "third", "fourth", "fifth", "sixth", "seventh", "eighth", "ninth", "tenth"];

    private static readonly (string Key, string Name, Regex Pattern)[] _traditions =
    [
        ("diwali", "Diwali", DiwaliRegex()),
        ("holi", "Holi", HoliRegex()),
        ("halloween", "Halloween", HalloweenRegex()),
        ("christmas", "Christmas", ChristmasRegex()),
        ("newyear", "New Year", NewYearRegex()),
        ("thanksgiving", "Thanksgiving", ThanksgivingRegex()),
        ("july4", "4th of July", JulyFourthRegex()),
        ("durgapuja", "Durga Puja", DurgaRegex())
    ];

    /// <summary>Finds the event that a file belongs to.</summary>
    /// <param name="folderPath">The path of the folder that has the file.</param>
    /// <returns>The event, or null if no folder name has a date.</returns>
    public static MemoryEvent? Parse(string folderPath)
    {
        ArgumentNullException.ThrowIfNull(folderPath);
        var parts = folderPath.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);

        MemoryEvent? untitled = null;
        for (var i = 0; i < parts.Length; i++)
        {
            var name = parts[i].Trim();
            var match = DatedFolderRegex().Match(name);
            if (match.Success && TryGetMonth(match.Groups[1].Value, match.Groups[2].Value, out var year, out var month))
            {
                int? day = int.TryParse(match.Groups[3].Value, out var d) && d >= 1 && d <= DateTime.DaysInMonth(year, month) ? d : null;
                var title = CleanTitle(match.Groups[4].Value);
                if (title.Length > 0)
                {
                    // The outermost folder with a title is the event, folders in it are days or cameras
                    return Create(year, month, day, title);
                }

                untitled = Create(year, month, day, GetTitleOfTrip(parts, i));
                continue;
            }

            // Such as 2015\5.May
            match = MonthFolderRegex().Match(name);
            if (match.Success && i > 0)
            {
                var yearMatch = YearFolderRegex().Match(parts[i - 1].Trim());
                if (yearMatch.Success
                    && TryGetMonth(yearMatch.Groups[1].Value, match.Groups[1].Value, out year, out month)
                    && CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(month).StartsWith(match.Groups[2].Value[..3], StringComparison.OrdinalIgnoreCase))
                {
                    untitled = new MemoryEvent(FormattableString.Invariant($"{year:D4}-{month:D2}|"), null, year, month, null, true, null, null, []);
                }
            }
        }

        return untitled;
    }

    /// <summary>Finds a date in names like IMG_20230409_120102.jpg, PXL_20230409.jpg or IMG-20190504-WA0001.jpg.</summary>
    /// <param name="fileName">The file name.</param>
    /// <returns>The date, with the time if the name has one.</returns>
    public static DateTime? GetFileNameDate(string fileName)
    {
        foreach (Match match in FileDateRegex().Matches(fileName))
        {
            if (!TryGetMonth(match.Groups[1].Value, match.Groups[2].Value, out var year, out var month))
            {
                continue;
            }

            var day = int.Parse(match.Groups[3].Value, CultureInfo.InvariantCulture);
            if (day < 1 || day > DateTime.DaysInMonth(year, month))
            {
                continue;
            }

            var date = new DateTime(year, month, day, 0, 0, 0, DateTimeKind.Local);
            return match.Groups[4].Success
                && int.TryParse(match.Groups[4].Value, out var hour) && hour < 24
                && int.TryParse(match.Groups[5].Value, out var minute) && minute < 60
                && int.TryParse(match.Groups[6].Value, out var second) && second < 60
                    ? date.AddHours(hour).AddMinutes(minute).AddSeconds(second)
                    : date;
        }

        return null;
    }

    /// <summary>Whether a file is no memory, such as a screenshot or a meme.</summary>
    /// <param name="folderPath">The folder.</param>
    /// <param name="fileName">The file name.</param>
    /// <returns>True if memories leave it out.</returns>
    public static bool IsClutter(string folderPath, string fileName)
        => ClutterFileRegex().IsMatch(fileName) || ClutterFolderRegex().IsMatch(folderPath);

    /// <summary>
    /// Finds the places that have more than one event. "Lakeville Ski Trip" and "Lakeville Reindeer Farm" both are at Lakeville.
    /// </summary>
    /// <param name="events">All events.</param>
    /// <returns>The key and the events of each place.</returns>
    public static IReadOnlyDictionary<string, IReadOnlyList<MemoryEvent>> GetPlaces(IReadOnlyCollection<MemoryEvent> events)
    {
        var all = events.SelectMany(e => e.Places).ToHashSet(StringComparer.Ordinal);
        var groups = new Dictionary<string, List<MemoryEvent>>(StringComparer.Ordinal);
        foreach (var item in events)
        {
            foreach (var place in item.Places)
            {
                // The shortest beginning that is a place on its own
                var words = place.Split(' ');
                var key = Enumerable.Range(1, words.Length)
                    .Select(count => string.Join(' ', words.Take(count)))
                    .First(all.Contains);
                if (!groups.TryGetValue(key, out var group))
                {
                    groups[key] = group = [];
                }

                if (!group.Contains(item))
                {
                    group.Add(item);
                }
            }
        }

        return groups
            .Where(g => g.Value.Max(e => e.MonthIndex) - g.Value.Min(e => e.MonthIndex) >= 2)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<MemoryEvent>)g.Value, StringComparer.Ordinal);
    }

    /// <summary>Finds out whether a title says when it was, like "Best of 2024" or "June Hikes".</summary>
    /// <param name="title">The title of an event.</param>
    /// <returns>True if it has a year or the name of a month.</returns>
    public static bool HasDate(string title) => TitleDateRegex().IsMatch(title);

    /// <summary>Gets the words of a title that tell events apart.</summary>
    /// <param name="title">The title of an event.</param>
    /// <returns>The words in lower case. There are none in titles like "Family fun".</returns>
    public static IReadOnlyList<string> GetNames(string title)
        => [.. WordRegex().Matches(VisitRegex().Replace(title, " ")).Select(w => w.Value.ToLowerInvariant()).Where(w => w.Length > 2 && !w.All(char.IsDigit) && !_vagueWords.Contains(w))];

    /// <summary>Whether a title has a word.</summary>
    /// <param name="title">The title of an event.</param>
    /// <param name="word">The word.</param>
    /// <returns>True if it does, in any letter case.</returns>
    public static bool HasWord(string title, string word) => WordRegex().Matches(title).Any(w => w.ValueSpan.Equals(word, StringComparison.OrdinalIgnoreCase));

    /// <summary>Whether a title says at what time of the day it was.</summary>
    /// <param name="title">The title of an event.</param>
    /// <returns>True for titles like "Sunset at the lake".</returns>
    public static bool HasTime(string title) => TitleTimeRegex().IsMatch(title);

    /// <summary>Whether a file came from someone else or was put together, going by its name. Its date can be wrong.</summary>
    /// <param name="fileName">The file name.</param>
    /// <returns>True for names of messengers, collages and pictures of screens.</returns>
    public static bool IsForwarded(string fileName) => ForwardedFileRegex().IsMatch(fileName);

    /// <summary>Gets a place the way its folder name writes it.</summary>
    /// <param name="title">The title of an event.</param>
    /// <param name="key">The key of the place.</param>
    /// <returns>The name.</returns>
    public static string GetPlaceName(string title, string key)
    {
        var words = WordRegex().Matches(title);
        var count = key.Split(' ').Length;
        for (var i = 0; i + count <= words.Count; i++)
        {
            if (string.Equals(string.Join(' ', words.Skip(i).Take(count).Select(w => w.Value)), key, StringComparison.OrdinalIgnoreCase))
            {
                return title.Substring(words[i].Index, words[i + count - 1].Index + words[i + count - 1].Length - words[i].Index);
            }
        }

        return key;
    }

    private static MemoryEvent Create(int year, int month, int? day, string? title)
    {
        var date = day is null
            ? FormattableString.Invariant($"{year:D4}-{month:D2}")
            : FormattableString.Invariant($"{year:D4}-{month:D2}-{day:D2}");
        if (title is null)
        {
            return new MemoryEvent(date + "|", null, year, month, day, false, null, null, []);
        }

        // "2021-05 Nevada Photos" and "2021-05 Nevada Videos GoPro" are one trip
        var shown = title;
        while (LastWordRegex().Match(shown) is { Success: true } last && _mediaWords.Contains(last.Groups[2].Value))
        {
            shown = last.Groups[1].Value.TrimEnd(' ', '-', '_', '&', '+', ',');
        }

        if (shown.Length == 0)
        {
            shown = title;
        }

        var key = date + "|" + string.Join(' ', WordRegex().Matches(shown).Select(w => w.Value.ToLowerInvariant()));
        if (BackupRegex().IsMatch(title))
        {
            return new MemoryEvent(date + "|backup", null, year, month, day, true, null, null, []);
        }

        var (traditionKey, tradition) = GetTradition(shown);
        return new MemoryEvent(key, shown, year, month, day, false, traditionKey, tradition, GetPlaceKeys(shown), GetVisit(title));
    }

    /// <summary>Reads "Visit#2", "Visit 2", "2nd Visit" and "Second visit".</summary>
    private static int? GetVisit(string title)
    {
        var match = VisitRegex().Match(title);
        if (!match.Success)
        {
            return null;
        }

        var text = match.Groups.Values.Skip(1).First(g => g.Success).Value;
        var number = int.TryParse(text, out var value) ? value : Array.FindIndex(_ordinals, o => o.Equals(text, StringComparison.OrdinalIgnoreCase)) + 1;
        return number is > 0 and < 100 ? number : null;
    }

    private static (string? Key, string? Name) GetTradition(string title)
    {
        foreach (var (key, name, pattern) in _traditions)
        {
            if (pattern.IsMatch(title))
            {
                return (key, name);
            }
        }

        var birthday = BirthdayRegex().Match(title);
        return birthday.Success
            ? ("birthday " + birthday.Groups[1].Value.ToLowerInvariant(), birthday.Groups[1].Value + "'s birthday")
            : (null, null);
    }

    private static List<string> GetPlaceKeys(string title)
    {
        var result = new List<string>();
        foreach (var segment in SegmentRegex().Split(VisitRegex().Replace(title, " ")))
        {
            var words = new List<string>();
            foreach (var word in WordRegex().Matches(segment).Select(w => w.Value.ToLowerInvariant()))
            {
                if (_placeEnds.Contains(word))
                {
                    break;
                }

                words.Add(word);
            }

            if (words.Count == 0
                || (words.Count == 1 && (words[0].Length < 2 || _notPlaces.Contains(words[0]) || words[0].All(char.IsDigit)))
                || BirthdayRegex().IsMatch(segment)
                || GatheringRegex().IsMatch(segment)
                || _traditions.Any(t => t.Pattern.IsMatch(string.Join(' ', words))))
            {
                continue;
            }

            result.Add(string.Join(' ', words));
        }

        return result;
    }

    /// <summary>In "2016 norway\vienna\2016\2016-03-20" the day belongs to vienna.</summary>
    private static string? GetTitleOfTrip(string[] parts, int index)
    {
        var trip = Array.FindIndex(parts, 0, index, p => YearTitleRegex().IsMatch(p) && !DatedFolderRegex().IsMatch(p));
        if (trip < 0)
        {
            return null;
        }

        for (var i = index - 1; i > trip; i--)
        {
            if (!YearFolderRegex().IsMatch(parts[i]))
            {
                return char.ToUpper(parts[i][0], CultureInfo.InvariantCulture) + parts[i][1..];
            }
        }

        return CleanTitle(YearTitleRegex().Match(parts[trip]).Groups[1].Value);
    }

    private static string CleanTitle(string title)
        => title.Replace('_', ' ').Trim(' ', '-', '.', '+', ',');

    private static bool TryGetMonth(string yearText, string monthText, out int year, out int month)
    {
        month = 0;
        return int.TryParse(yearText, out year)
            && int.TryParse(monthText, out month)
            && year >= 1950 && year <= DateTime.Now.Year + 1
            && month is >= 1 and <= 12;
    }

    [GeneratedRegex(@"(?<!\d)(19|20)\d\d(?!\d)|\b(jan(uary)?|feb(ruary)?|mar(ch)?|apr(il)?|may|june?|july?|aug(ust)?|sept?(ember)?|oct(ober)?|nov(ember)?|dec(ember)?)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleDateRegex();

    /// <summary>These are about people, so nobody visits them again.</summary>
    [GeneratedRegex(@"\b(farewell|dinner|lunch|brunch|breakfast|potluck|wedding|engagement|reception|sangeet|mehndi|haldi|graduation|commencement|convo|convocation|housewarming|anniversary|funeral|reunion|party|baby\s?shower)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex GatheringRegex();

    [GeneratedRegex(@"sun\s?(rise|set)|\b(morning|midnight|night|evening|breakfast|brunch|lunch|dinner)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TitleTimeRegex();

    [GeneratedRegex(@"-WA\d+|^FB_IMG|^received_|collage|-EFFECTS|\.(png|gif|bmp)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ForwardedFileRegex();

    [GeneratedRegex(@"^(\d{4})-(\d{2})(?:-(\d{2}))?(?!\d)(.*)$")]
    private static partial Regex DatedFolderRegex();

    [GeneratedRegex(@"^(\d{1,2})[\s._-]+([A-Za-z]{3,9})$")]
    private static partial Regex MonthFolderRegex();

    [GeneratedRegex(@"^(\d{4})(?:-Pre)?$", RegexOptions.IgnoreCase)]
    private static partial Regex YearFolderRegex();

    [GeneratedRegex(@"^(?:19|20)\d{2}[\s_-]+(\D.*)$")]
    private static partial Regex YearTitleRegex();

    [GeneratedRegex(@"(?<!\d)((?:19|20)\d{2})[-_.]?(\d{2})[-_.]?(\d{2})(?:(?:[-_ T.]|\sat\s)*(\d{2})[-_.:]?(\d{2})[-_.:]?(\d{2})(?:\d{3})?)?(?!\d)")]
    private static partial Regex FileDateRegex();

    [GeneratedRegex(@"screen[\s_-]?(shot|record)|snapchat|\bmeme", RegexOptions.IgnoreCase)]
    private static partial Regex ClutterFileRegex();

    [GeneratedRegex(@"(?:^|[/\\])[^/\\]*(?:screen[\s_-]?shots?|9gag|\bmemes?\b|snapchat|pixel studio|stickers|\bmotivation|current topics)[^/\\]*(?:[/\\]|$)", RegexOptions.IgnoreCase)]
    private static partial Regex ClutterFolderRegex();

    [GeneratedRegex(@"[\p{L}\p{N}]+(?:['’][\p{L}]+)?")]
    private static partial Regex WordRegex();

    [GeneratedRegex(@"^(.*?)[\s_-]*\b([\p{L}\p{N}]+)$")]
    private static partial Regex LastWordRegex();

    [GeneratedRegex(@"[+&,/()]|\bvia\b|\band\b", RegexOptions.IgnoreCase)]
    private static partial Regex SegmentRegex();

    [GeneratedRegex(@"\bvisit\s*[#-]?\s*(\d{1,2})\b|\b(\d{1,2})(?:st|nd|rd|th)[\s-]*visit\b|\b(first|second|third|fourth|fifth|sixth|seventh|eighth|ninth|tenth)[\s-]+visit\b", RegexOptions.IgnoreCase)]
    private static partial Regex VisitRegex();

    [GeneratedRegex(@"\bphone backup\b|^(?:final )?backup$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupRegex();

    [GeneratedRegex(@"\b(\p{L}+)(?:['’]s)?\s+(?:bday|b'day|birthday)\b", RegexOptions.IgnoreCase)]
    private static partial Regex BirthdayRegex();

    [GeneratedRegex(@"\b(?:diwali|deepavali)\b", RegexOptions.IgnoreCase)]
    private static partial Regex DiwaliRegex();

    [GeneratedRegex(@"\bholi\b", RegexOptions.IgnoreCase)]
    private static partial Regex HoliRegex();

    [GeneratedRegex(@"\bhall?owe+n\b", RegexOptions.IgnoreCase)]
    private static partial Regex HalloweenRegex();

    [GeneratedRegex(@"\b(?:christmas|xmas)\b", RegexOptions.IgnoreCase)]
    private static partial Regex ChristmasRegex();

    [GeneratedRegex(@"\bnye\b|\bnew year'?s?\b", RegexOptions.IgnoreCase)]
    private static partial Regex NewYearRegex();

    [GeneratedRegex(@"\bthanks?giving\b|\bthankgiving\b", RegexOptions.IgnoreCase)]
    private static partial Regex ThanksgivingRegex();

    [GeneratedRegex(@"\bjuly 4th\b|\b4th of july\b", RegexOptions.IgnoreCase)]
    private static partial Regex JulyFourthRegex();

    [GeneratedRegex(@"\bdurga\b|\bdus+h?ah?a?ra\b|\bdussehra\b", RegexOptions.IgnoreCase)]
    private static partial Regex DurgaRegex();
}
