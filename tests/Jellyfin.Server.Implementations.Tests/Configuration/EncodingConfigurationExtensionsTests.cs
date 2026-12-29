using System;
using System.IO;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Model.Configuration;
using Moq;
using Xunit;

namespace Jellyfin.Server.Implementations.Tests.Configuration;

public class EncodingConfigurationExtensionsTests
{
    private const string CachePath = "cache";
    private const string CustomPath = "custom";
    private static readonly string _defaultPath = Path.Combine(CachePath, "transcodes");

    private readonly Mock<IApplicationPaths> _paths = new();
    private readonly Mock<IConfigurationManager> _config = new();

    public EncodingConfigurationExtensionsTests()
    {
        _paths.Setup(p => p.CachePath).Returns(CachePath);
        _config.Setup(c => c.CommonApplicationPaths).Returns(_paths.Object);
    }

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    public void GetTranscodePath_NotConfigured_ReturnsDefault(string? configured)
    {
        Configure(configured);

        Assert.Equal(_defaultPath, _config.Object.GetTranscodePath());
    }

    [Fact]
    public void GetTranscodePath_Available_ReturnsConfigured()
    {
        Configure(CustomPath);

        Assert.Equal(CustomPath, _config.Object.GetTranscodePath());
        _paths.Verify(p => p.CreateAndCheckMarker(_defaultPath, It.IsAny<string>(), It.IsAny<bool>()), Times.Never);
    }

    [Theory]
    [InlineData(typeof(DirectoryNotFoundException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(UnauthorizedAccessException))]
    public void GetTranscodePath_Unavailable_ReturnsDefaultUntilAvailable(Type exceptionType)
    {
        var options = Configure(CustomPath);
        _paths.Setup(p => p.CreateAndCheckMarker(CustomPath, "transcode", true))
            .Throws((Exception)Activator.CreateInstance(exceptionType)!);

        Assert.Equal(_defaultPath, _config.Object.GetTranscodePath());
        Assert.Equal(CustomPath, options.TranscodingTempPath);

        _paths.Setup(p => p.CreateAndCheckMarker(CustomPath, "transcode", true));
        Assert.Equal(CustomPath, _config.Object.GetTranscodePath());
    }

    [Fact]
    public void GetTranscodePath_UsedForOtherPurpose_Throws()
    {
        Configure(CustomPath);
        _paths.Setup(p => p.CreateAndCheckMarker(CustomPath, "transcode", true)).Throws<InvalidOperationException>();

        Assert.Throws<InvalidOperationException>(() => _config.Object.GetTranscodePath());
    }

    private EncodingOptions Configure(string? path)
    {
        var options = new EncodingOptions { TranscodingTempPath = path! };
        _config.Setup(c => c.GetConfiguration("encoding")).Returns(options);
        return options;
    }
}
