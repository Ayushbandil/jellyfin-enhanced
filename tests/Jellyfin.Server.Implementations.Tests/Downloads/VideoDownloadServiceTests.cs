using System;
using System.Linq;
using Emby.Server.Implementations.Downloads;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Downloads;

public class VideoDownloadServiceTests
{
    [Theory]
    [InlineData(3840, 2160, 59.94f, 100, "original,1080p60,1080p30,720p60,720p30")]
    [InlineData(2160, 3840, 60f, 100, "original,1080p60,1080p30,720p60,720p30")]
    [InlineData(3840, 2160, 29.97f, 100, "original,1080p30,720p30")]
    [InlineData(2704, 1520, 239.76f, 100, "original,1080p60,1080p30,720p60,720p30")]
    [InlineData(1920, 1080, 60f, 50, "original,1080p30,720p60,720p30")]
    [InlineData(1920, 1080, 239.76f, 50, "original,1080p60,1080p30,720p60,720p30")]
    [InlineData(1920, 1080, 30.02f, 17, "original,720p30")]
    [InlineData(1280, 720, 60f, 17, "original,720p30")]
    [InlineData(1280, 720, 30f, 17, "original")]
    [InlineData(640, 480, 60f, 17, "original")]
    [InlineData(3840, 2160, 60f, 3, "original")]
    [InlineData(3840, 2160, null, 100, "original,1080p30,720p30")]
    [InlineData(0, 0, 30f, 100, "original")]
    public void GetOptions_OnlySmaller(int width, int height, float? frameRate, int mbps, string expected)
    {
        var options = VideoDownloadService.GetOptions(width, height, frameRate, mbps * 1_000_000L / 8 * 60, TimeSpan.FromMinutes(1));

        Assert.Equal(expected, string.Join(',', options.Select(i => i.Id)));
    }

    [Fact]
    public void GetOptions_UprightVideo_StaysUpright()
    {
        var option = VideoDownloadService.GetOptions(2160, 3840, 50, 1_000_000_000, TimeSpan.FromMinutes(1))[1];

        Assert.Equal((1080, 1920, 50, 75_000_000), (option.Width, option.Height, option.FrameRate, option.Size));
    }

    [Fact]
    public void GetOptions_UnknownDuration_OnlyOriginal()
        => Assert.Single(VideoDownloadService.GetOptions(3840, 2160, 60, 1_000_000_000, TimeSpan.Zero));
}
