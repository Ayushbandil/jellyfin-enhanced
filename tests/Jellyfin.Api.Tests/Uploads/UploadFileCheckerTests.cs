using System;
using System.Linq;
using Jellyfin.Api.Uploads;
using Xunit;

namespace Jellyfin.Api.Tests.Uploads;

public static class UploadFileCheckerTests
{
    [Theory]
    [InlineData("a.jpg", true)]
    [InlineData("a.HEIC", true)]
    [InlineData("a.b.mp4", true)]
    [InlineData("a.exe", false)]
    [InlineData("a.jpg.exe", false)]
    [InlineData("a.svg", false)]
    [InlineData("a.m3u8", false)]
    [InlineData("a", false)]
    public static void IsAcceptedName_Extension_IsChecked(string name, bool expected)
        => Assert.Equal(expected, UploadFileChecker.IsAcceptedName(name));

    [Theory]
    [InlineData(".jpg", "FFD8FFE000104A4649460001", true)]
    [InlineData(".jpg", "89504E470D0A1A0A00000000", true)]
    [InlineData(".heic", "FFD8FFE000104A4649460001", true)]
    [InlineData(".jpg", "00000018667479706D696631", false)]
    [InlineData(".jpg", "4D5A90000300000004000000", false)]
    [InlineData(".mp4", "FFD8FFE000104A4649460001", false)]
    [InlineData(".png", "89504E470D0A1A0A0000000D", true)]
    [InlineData(".gif", "474946383961010001000000", true)]
    [InlineData(".webp", "524946460000000057454250", true)]
    [InlineData(".avi", "524946460000000057454250", false)]
    [InlineData(".avi", "524946460000000041564920", true)]
    [InlineData(".mkv", "1A45DFA30000000000000000", true)]
    [InlineData(".heic", "00000018667479706D696631", true)]
    [InlineData(".heic", "000000186674797069736F6D", false)]
    [InlineData(".mp4", "000000186674797069736F6D", true)]
    [InlineData(".mp4", "000000186674797068656963", false)]
    [InlineData(".mp4", "4D5A90000300000004000000", false)]
    [InlineData(".exe", "4D5A90000300000004000000", false)]
    [InlineData(".jpg", "FFD8FF", false)]
    public static void HasMatchingHeader_FirstBytes_AreChecked(string extension, string header, bool expected)
        => Assert.Equal(expected, UploadFileChecker.HasMatchingHeader(extension, Convert.FromHexString(header)));

    [Theory]
    [InlineData(188, 0, true)]
    [InlineData(192, 4, true)]
    [InlineData(200, 0, false)]
    public static void HasMatchingHeader_Mts_NeedsTwoPackets(int length, int start, bool expected)
    {
        var header = new byte[512];
        foreach (var i in Enumerable.Range(0, 2))
        {
            header[start + (i * length)] = 0x47;
        }

        Assert.Equal(expected, UploadFileChecker.HasMatchingHeader(".mts", header));
    }
}
