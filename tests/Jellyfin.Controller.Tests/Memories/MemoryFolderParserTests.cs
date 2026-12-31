using System;
using System.Linq;
using MediaBrowser.Controller.Memories;
using Xunit;

namespace Jellyfin.Controller.Tests.Memories;

public class MemoryFolderParserTests
{
    [Theory]
    [InlineData(@"C:\Photos\2024\2024-07 Stonefield", "Stonefield", 2024, 7, null)]
    [InlineData(@"C:\Photos\2024\2024-07 Stonefield\GoPro", "Stonefield", 2024, 7, null)]
    [InlineData("/photos/2024-05-11 Aurora", "Aurora", 2024, 5, 11)]
    [InlineData("/photos/2013-02-27seaside", "seaside", 2013, 2, 27)]
    [InlineData("/photos/2014-07-26_TF_Campus Orientation", "TF Campus Orientation", 2014, 7, 26)]
    [InlineData("/photos/2021-05 Nevada Videos Gopro", "Nevada", 2021, 5, null)]
    [InlineData("/photos/2024-07 Timber Peak Visit#2", "Timber Peak Visit#2", 2024, 7, null)]
    [InlineData("/photos/2016 norway/vienna/2016/2016-03-20", "Vienna", 2016, 3, 20)]
    [InlineData("/photos/2016 norway/2016/2016-02-18", "norway", 2016, 2, 18)]
    [InlineData("/photos/Whole_set/2013-10-01", null, 2013, 10, 1)]
    [InlineData("/photos/2016-05 Ireland/2016-05-12", "Ireland", 2016, 5, null)]
    [InlineData("/photos/2016-02-31 Odd", "Odd", 2016, 2, null)]
    public void Parse_EventFolder_ReadsDateAndTitle(string path, string? title, int year, int month, int? day)
    {
        var result = MemoryFolderParser.Parse(path);

        Assert.NotNull(result);
        Assert.False(result.IsCollection);
        Assert.Equal((title, year, month, day), (result.Title, result.Year, result.Month, result.Day));
    }

    [Theory]
    [InlineData("/photos/2025-09 Phone Backup", 2025, 9)]
    [InlineData("/photos/2019-09 Phone Backup Old", 2019, 9)]
    [InlineData("/photos/2016-04-20 Backup", 2016, 4)]
    [InlineData("/photos/2015/5.May", 2015, 5)]
    [InlineData("/photos/2016/9.Sept", 2016, 9)]
    public void Parse_BackupOrMonth_IsNoEvent(string path, int year, int month)
    {
        var result = MemoryFolderParser.Parse(path);

        Assert.NotNull(result);
        Assert.True(result.IsCollection);
        Assert.Null(result.Title);
        Assert.Equal((year, month), (result.Year, result.Month));
    }

    [Theory]
    [InlineData("/photos/100GOPRO")]
    [InlineData("/photos/8-22 PB photos")]
    [InlineData("/photos/2022 All Snow Drone")]
    [InlineData("/photos/2024-13 Nothing")]
    [InlineData("/photos/2015/5.Party")]
    [InlineData("/photos/2024-0711")]
    public void Parse_NoDate_ReturnsNull(string path)
        => Assert.Null(MemoryFolderParser.Parse(path));

    [Theory]
    [InlineData("2024-07 Timber Peak Visit#2", 2, "timber peak")]
    [InlineData("2024-07 Timber Peak visit 2", 2, "timber peak")]
    [InlineData("2025-08 Greenland 2nd Visit", 2, "greenland")]
    [InlineData("2025-08 Greenland 3rd visit Photos", 3, "greenland")]
    [InlineData("2025-12 Desert Valley AlexRobin 2nd Visit", 2, "desert valley alexrobin")]
    [InlineData("2025-08 Third Visit Greenland", 3, "greenland")]
    [InlineData("2024-11 1st Diwali Home", null, null)]
    [InlineData("2024-07 Visitor Center", null, "visitor center")]
    public void Parse_Visit_FindsNumberAndPlace(string folder, int? visit, string? place)
    {
        var result = MemoryFolderParser.Parse("/photos/" + folder)!;

        Assert.Equal((visit, place), (result.Visit, result.Places.FirstOrDefault()));
    }

    [Fact]
    public void Parse_SplitTrip_HasOneKey()
        => Assert.Single(new[] { "2021-05 Nevada Photos", "2021-05 Nevada Videos Gopro", "2021-05 Nevada Videos Phone", "2021-05 Nevada" }
            .Select(f => MemoryFolderParser.Parse("/photos/" + f)!.Key)
            .Distinct());

    [Theory]
    [InlineData("2024-10 Robin Bday & Halloween", "Halloween")]
    [InlineData("2025-11 Haloween Robin Bday", "Halloween")]
    [InlineData("2025-10 Diwali Celebrations", "Diwali")]
    [InlineData("2022-11 Lakeville Thankgiving", "Thanksgiving")]
    [InlineData("2018-07-06 Alex 4th Bday", null)]
    [InlineData("2024-03 Robin Bday", "Robin's birthday")]
    [InlineData("2024-07 Holiday", null)]
    public void Parse_Festival_FindsTradition(string folder, string? tradition)
        => Assert.Equal(tradition, MemoryFolderParser.Parse("/photos/" + folder)!.Tradition);

    [Fact]
    public void GetPlaces_SeveralVisits_AreGrouped()
    {
        var events = new[]
        {
            "2023-09 Timber Peak Visit#1", "2024-07 Timber Peak Visit#2",
            "2024-02 Lakeville Reindeer Farm", "2024-12 Lakeville Ski Trip", "2024-01 Lakeville + Snowboarding",
            "2022-12 Desert Valley & Canyon baby", "2025-12 Desert Valley AlexRobin 2nd Visit",
            "2025-06 Madeira Trip Group", "2026-03 Madeira",
            "2025-04 Wedding Master", "2023-04 AB Wedding", "2024-07 Stonefield",
            "2024-10 Diwali", "2025-10 Diwali Celebrations",
            "2024-08 Lake Willow Camping two of us", "2024-09 Lake Alder"
        }.Select(f => MemoryFolderParser.Parse("/photos/" + f)!).ToList();

        var places = MemoryFolderParser.GetPlaces(events);

        Assert.Equal(["desert valley", "lakeville", "madeira", "timber peak"], places.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(3, places["lakeville"].Count);
        Assert.Equal("Timber Peak", MemoryFolderParser.GetPlaceName("Timber Peak Visit#2", "timber peak"));
    }

    [Theory]
    [InlineData("Best of 2024", true)]
    [InlineData("June Hikes", true)]
    [InlineData("Hiking Sept", true)]
    [InlineData("Stonefield", false)]
    [InlineData("Mayan Ruins", false)]
    [InlineData("Marchlands 12024", false)]
    public void HasDate_FindsYearsAndMonths(string title, bool expected)
        => Assert.Equal(expected, MemoryFolderParser.HasDate(title));

    [Theory]
    [InlineData("IMG_20230409_120102.jpg", "2023-04-09 12:01:02")]
    [InlineData("PXL_20230409_120102345.MP.jpg", "2023-04-09 12:01:02")]
    [InlineData("IMG-20190504-WA0001.jpg", "2019-05-04 00:00:00")]
    [InlineData("WhatsApp Image 2023-04-09 at 12.01.02.jpeg", "2023-04-09 12:01:02")]
    [InlineData("DSC_0012.jpg", null)]
    [InlineData("20231399.jpg", null)]
    [InlineData("1234202304091.jpg", null)]
    public void GetFileNameDate_ReadsDate(string name, string? expected)
        => Assert.Equal(expected, MemoryFolderParser.GetFileNameDate(name)?.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture));

    [Theory]
    [InlineData("/photos/2024-07 Stonefield", "Screenshot_20240701.png", true)]
    [InlineData("/photos/9GAG, memes etc", "a.jpg", true)]
    [InlineData(@"C:\Photos\Pixel Studio", "a.jpg", true)]
    [InlineData("/photos/2024-07 Stonefield", "IMG_1.jpg", false)]
    public void IsClutter_FindsScreenshotsAndMemes(string folder, string name, bool expected)
        => Assert.Equal(expected, MemoryFolderParser.IsClutter(folder, name));

    [Theory]
    [InlineData("2024-03 Smith farewell")]
    [InlineData("2024-03 Dinner with Sam")]
    [InlineData("2024-03 Sam Wedding")]
    public void Parse_Gathering_IsNoPlaceToVisit(string folder)
        => Assert.Empty(MemoryFolderParser.Parse("/photos/" + folder)!.Places);

    [Theory]
    [InlineData("Sunrise at the lake", true)]
    [InlineData("Night Market", true)]
    [InlineData("Stonefield", false)]
    public void HasTime_FindsTimesOfTheDay(string title, bool expected)
        => Assert.Equal(expected, MemoryFolderParser.HasTime(title));

    [Theory]
    [InlineData("IMG-20190504-WA0001.jpg", true)]
    [InlineData("FB_IMG_1556.jpg", true)]
    [InlineData("scan.png", true)]
    [InlineData("IMG_20190504_120102.jpg", false)]
    public void IsForwarded_FindsPicturesFromOthers(string name, bool expected)
        => Assert.Equal(expected, MemoryFolderParser.IsForwarded(name));

    [Theory]
    [InlineData("Lake Rowena Christmas", "rowena", true)]
    [InlineData("LAKE ROWENA", "Rowena", true)]
    [InlineData("Lake Rowenas", "Rowena", false)]
    public void HasWord_Title_OnlyWholeWords(string title, string word, bool expected)
        => Assert.Equal(expected, MemoryFolderParser.HasWord(title, word));
}
