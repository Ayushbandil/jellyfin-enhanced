using System;
using System.IO;
using System.Linq;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Library;

public sealed class UploadOverlayTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "jellyfin-uploads-" + Guid.NewGuid().ToString("N"));
    private readonly string _uploads;
    private readonly string _library;
    private readonly string _state;
    private readonly Guid _user = Guid.NewGuid();
    private readonly IFileSystem _fileSystem;

    public UploadOverlayTests()
    {
        _uploads = Path.Combine(_root, "Uploads");
        _library = Path.Combine(_root, "media", "Photos");
        _state = Path.Combine(_root, "data", "uploads.json");
        Directory.CreateDirectory(Path.Combine(_library, "Trip", "Phone"));

        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.GetFileSystemInfo(It.IsAny<string>())).Returns((string path) => GetInfo(path));
        _fileSystem = fileSystem.Object;
        UploadOverlay.Configure(_uploads, _state);
    }

    [Fact]
    public void GetUploadFolder_NestedLibrary_StartsAtOutermostLibraryFolder()
    {
        var folder = GetUploadFolder(Path.Combine(_library, "Trip", "Phone"), Path.Combine(_library, "Trip"), _library);

        Assert.Equal(Path.Combine(_uploads, "ash", "Photos", "Trip", "Phone"), folder);
        Assert.Equal(Path.Combine(_library, "Trip", "Phone", "a.jpg"), UploadOverlay.ToLibraryPath(Path.Combine(folder, "a.jpg")));
    }

    [Fact]
    public void GetUploadFolder_TopOfLibrary_IsLibraryFolderName()
        => Assert.Equal(Path.Combine(_uploads, "ash", "Photos"), GetUploadFolder(_library, _library));

    [Fact]
    public void GetUploadFolder_SameFolderName_GetsOtherName()
    {
        var other = Path.Combine(_root, "other", "Photos");
        GetUploadFolder(_library, _library, other);

        // Windows tells them apart by the drive first
        var expected = OperatingSystem.IsWindows() ? $"Photos ({Path.GetPathRoot(other)![0]})" : "Photos (2)";
        Assert.Equal(Path.Combine(_uploads, "ash", expected), GetUploadFolder(other, _library, other));
    }

    [Theory]
    [InlineData("a/b", "a_b")]
    [InlineData("..", "_")]
    [InlineData("CON", "_CON")]
    [InlineData(".hidden", "hidden")]
    public void GetUploadFolder_UserNames_AreSafeFolderNames(string name, string expected)
        => Assert.Equal(Path.Combine(_uploads, expected, "Photos"), UploadOverlay.GetUploadFolder(_library, [_library], _user, name));

    [Fact]
    public void Merge_Upload_IsAddedWithIdOfLibraryPath()
    {
        var upload = Put(Path.Combine(GetUploadFolder(Path.Combine(_library, "Trip"), _library), "new.jpg"), "new");

        var merged = UploadOverlay.Merge(Path.Combine(_library, "Trip"), List(Path.Combine(_library, "Trip")), _fileSystem);

        Assert.Equal(["Phone", "new.jpg"], merged.Select(e => e.Name));
        Assert.Equal(Path.Combine(_library, "Trip", "new.jpg"), UploadOverlay.ToIdPath(upload));
    }

    [Theory]
    [InlineData("0123456789", 1)] // copied
    [InlineData("01234", 1)] // still being copied
    [InlineData("\0\0\0\0\0\0\0\0\0\0", 1)] // still being copied, with the full size already
    [InlineData("other file", 2)]
    [InlineData("a longer other file", 2)]
    public void Merge_LibraryHasSameName_HidesOnlyTheSameFile(string libraryContent, int expected)
    {
        Put(Path.Combine(GetUploadFolder(_library, _library), "a.jpg"), "0123456789");
        Put(Path.Combine(_library, "a.jpg"), libraryContent);

        Assert.Equal(expected, UploadOverlay.Merge(_library, List(_library), _fileSystem).Count(e => e.Name == "a.jpg"));
    }

    [Fact]
    public void Merge_EmptyUploadFolder_IsNotShown()
    {
        Directory.CreateDirectory(Path.Combine(GetUploadFolder(_library, _library), "Empty", "Deep"));

        Assert.Equal(["Trip"], UploadOverlay.Merge(_library, List(_library), _fileSystem).Select(e => e.Name));
    }

    [Fact]
    public void Merge_UploadsMissing_Throws()
    {
        GetUploadFolder(_library, _library);
        Directory.Delete(_uploads, true);

        Assert.Throws<UploadsUnavailableException>(() => UploadOverlay.Merge(_library, List(_library), _fileSystem));

        // Not even an empty folder in its place may look like the real one
        Directory.CreateDirectory(_uploads);
        UploadOverlay.Configure(_uploads, _state);
        Assert.False(UploadOverlay.IsAvailable);
        Assert.Throws<UploadsUnavailableException>(() => UploadOverlay.Merge(_library, List(_library), _fileSystem));
    }

    [Fact]
    public void Merge_Off_ReturnsTheSameListing()
    {
        Put(Path.Combine(GetUploadFolder(_library, _library), "a.jpg"), "a");
        UploadOverlay.Configure(null, _state);
        var entries = List(_library);

        Assert.Same(entries, UploadOverlay.Merge(_library, entries, _fileSystem));
        Assert.False(UploadOverlay.IsAvailable);
    }

    [Fact]
    public void GetWaitingFiles_FindsNestedFilesOfOneOrAllUsers()
    {
        Assert.Empty(UploadOverlay.GetWaitingFiles());

        var folder = GetUploadFolder(_library, _library);
        Put(Path.Combine(folder, "a.jpg"), "a");
        Put(Path.Combine(folder, "Trip", "b.jpg"), "b");
        Put(Path.Combine(folder, ".hidden.jpg"), "c");
        Put(Path.Combine(UploadOverlay.GetUploadFolder(_library, [_library], Guid.NewGuid(), "sam"), "d.jpg"), "d");

        Assert.Equal(["a.jpg", "b.jpg", "d.jpg"], UploadOverlay.GetWaitingFiles().Select(f => f.Name).Order());
        Assert.Equal(["a.jpg", "b.jpg"], UploadOverlay.GetWaitingFiles(Path.Combine(_uploads, "ash")).Select(f => f.Name).Order());
    }

    [Fact]
    public void GetWaitingFiles_UploadsMissingOrOff()
    {
        Directory.Delete(_uploads, true);
        Assert.Throws<UploadsUnavailableException>(() => UploadOverlay.GetWaitingFiles());

        UploadOverlay.Configure(null, _state);
        Assert.Empty(UploadOverlay.GetWaitingFiles());
    }

    [Fact]
    public void GetFreeName_Taken_AddsNumber()
    {
        Put(Path.Combine(_library, "a.jpg"), "a");
        Put(Path.Combine(GetUploadFolder(_library, _library), "A (1).jpg"), "a");

        Assert.Equal("a (2).jpg", UploadOverlay.GetFreeName(_library, "a.jpg"));
    }

    [Theory]
    [InlineData("a.jpg", 1, 0, true)]
    [InlineData("a.jpg", 2, 1700000000000, true)]
    [InlineData("a.jpg", 3, 1700000000000, true)]
    [InlineData("a.jpg", 2, 1700000060000, false)]
    [InlineData("a.jpg", 2, 0, false)]
    [InlineData("a.jpg", 4, 1700000000000, false)]
    [InlineData("b.jpg", 1, 1700000000000, false)]
    public void HasSameFile_NumberedNames_AreChecked(string name, long size, long lastModified, bool expected)
    {
        foreach (var (existing, content) in new[] { ("a.jpg", "1"), ("a (1).jpg", "22"), ("a (2).jpg", "333") })
        {
            File.SetLastWriteTimeUtc(Put(Path.Combine(_library, existing), content), DateTimeOffset.FromUnixTimeMilliseconds(1700000000000).UtcDateTime);
        }

        Assert.Equal(expected, UploadOverlay.HasSameFile(_library, name, size, lastModified));
    }

    [Fact]
    public void IsUpload_SimilarName_IsNot()
    {
        Assert.False(UploadOverlay.IsUpload(_uploads + "2" + Path.DirectorySeparatorChar + "a.jpg"));
        Assert.False(UploadOverlay.IsUpload(_uploads));
        Assert.True(UploadOverlay.IsUpload(Path.Combine(_uploads, "ash", "a.jpg")));
    }

    [Theory]
    [InlineData("ash", true)]
    [InlineData("ash/Photos", true)]
    [InlineData("ash/Photos/Trip", false)]
    [InlineData("", false)]
    public void IsTopFolder_OnlyUserAndLibraryFolders(string path, bool expected)
        => Assert.Equal(expected, UploadOverlay.IsTopFolder(Path.Combine(_uploads, path.Replace('/', Path.DirectorySeparatorChar)).TrimEnd(Path.DirectorySeparatorChar)));

    public void Dispose()
    {
        UploadOverlay.Configure(null, _state);
        Directory.Delete(_root, true);
    }

    private static FileSystemMetadata GetInfo(string path)
        => new() { FullName = path, Name = Path.GetFileName(path), IsDirectory = Directory.Exists(path), Exists = true };

    private static FileSystemMetadata[] List(string path)
        => Directory.EnumerateFileSystemEntries(path).Select(GetInfo).ToArray();

    private static string Put(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private string GetUploadFolder(string folder, params string[] libraries)
        => UploadOverlay.GetUploadFolder(folder, libraries, _user, "ash");
}
