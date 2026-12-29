using System;
using System.IO;
using System.Threading.Tasks;
using Jellyfin.Drawing;
using Xunit;

namespace Jellyfin.Server.Integration.Tests;

public static class HeicConverterTests
{
    [Theory]
    [InlineData("FFD8FFE000104A4649460001", true)]
    [InlineData("89504E470D0A1A0A0000000D", true)]
    [InlineData("474946383961010001000000", true)]
    [InlineData("524946460000000057454250", true)]
    [InlineData("524946460000000041564920", false)]
    [InlineData("000000186674797068656963", false)]
    [InlineData("", false)]
    public static void IsOtherPhoto_FirstBytes_AreChecked(string header, bool expected)
        => Assert.Equal(expected, HeicConverter.IsOtherPhoto(Convert.FromHexString(header)));

    [Fact]
    public static async Task ConvertAsync_JpgNamedHeic_IsCopied()
    {
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var source = Path.Combine(folder.FullName, "a.heic");
            var target = Path.Combine(folder.FullName, "a.jpg");
            var content = Convert.FromHexString("FFD8FFE000104A46494600010100FFD9");
            await File.WriteAllBytesAsync(source, content, TestContext.Current.CancellationToken);

            // There is no ffmpeg at this path, so it must not be needed
            await HeicConverter.ConvertAsync(Path.Combine(folder.FullName, "no-ffmpeg"), source, target);

            Assert.Equal(content, await File.ReadAllBytesAsync(target, TestContext.Current.CancellationToken));
            Assert.Equal(2, Directory.GetFiles(folder.FullName).Length);
        }
        finally
        {
            folder.Delete(true);
        }
    }
}
