using System.Collections.Generic;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

[Collection("LibraryManagerTests")]
public class VideoDeletePathsTests
{
    private static readonly string _folder = Path.Combine(Path.GetTempPath(), "Trip");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GetDeletePaths_HomeVideo_KeepsFolderAndOtherFiles(bool isInMixedFolder)
    {
        var video = new Video { Path = Path.Combine(_folder, "VID_1.mp4"), IsInMixedFolder = isInMixedFolder };

        Assert.Equal(["VID_1.en.srt", "VID_1.mp4", "VID_1.nfo"], GetDeletedNames(video));
    }

    [Fact]
    public void GetDeletePaths_MovieInOwnFolder_DeletesFolder()
    {
        var movie = new Movie { Path = Path.Combine(_folder, "VID_1.mp4"), IsInMixedFolder = false };

        Assert.Equal(["Trip"], GetDeletedNames(movie));
    }

    [Fact]
    public void GetDeletePaths_MovieInMixedFolder_KeepsFilesOfOtherMovies()
    {
        var movie = new Movie { Path = Path.Combine(_folder, "VID_1.mp4"), IsInMixedFolder = true };

        Assert.Equal(["VID_1-poster.jpg", "VID_1.en.srt", "VID_1.jpg", "VID_1.mp4", "VID_1.nfo"], GetDeletedNames(movie));
    }

    private static string[] GetDeletedNames(Video video)
    {
        string[] names = ["VID_1.jpg", "VID_1-poster.jpg", "VID_10.jpg", "VID_1 notes.txt", "VID_1.en.srt", "VID_1.nfo", "VID_10.srt"];
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetFileSystemInfo(It.IsAny<string>()))
            .Returns((string p) => new FileSystemMetadata { FullName = p });
        fileSystem.Setup(f => f.GetFiles(_folder, It.IsAny<IReadOnlyList<string>>(), false, false))
            .Returns((string _, IReadOnlyList<string> extensions, bool _, bool _) => names
                .Where(n => extensions.Contains(Path.GetExtension(n)))
                .Select(n => new FileSystemMetadata { FullName = Path.Combine(_folder, n) }));
        BaseItem.FileSystem = fileSystem.Object;

        return video.GetDeletePaths().Select(p => Path.GetFileName(p.FullName)).Order(System.StringComparer.Ordinal).ToArray();
    }
}
