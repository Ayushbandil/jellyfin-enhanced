using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading.Tasks;
using Jellyfin.Api.Helpers;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Jellyfin.Api.Tests.Helpers;

public class ZipDownloadHelperTests
{
    [Theory]
    [InlineData("Holiday 2024", "Holiday 2024")]
    [InlineData("a/b\\c:d", "a_b_c_d")]
    [InlineData("..", "_")]
    [InlineData("What?. ", "What_")]
    [InlineData("", "_")]
    [InlineData(null, "_")]
    public void GetSafeName_ReturnsExpected(string? name, string expected)
        => Assert.Equal(expected, ZipDownloadHelper.GetSafeName(name));

    [Fact]
    public async Task WriteAsync_KeepsFoldersRenamesDuplicatesAndListsMissing()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var first = Path.Combine(dir.FullName, "IMG.jpg");
            await File.WriteAllTextAsync(first, "first", TestContext.Current.CancellationToken);
            var second = Path.Combine(dir.CreateSubdirectory("other").FullName, "img.jpg");
            await File.WriteAllTextAsync(second, "second", TestContext.Current.CancellationToken);

            var zip = new ZipDownloadHelper(NullLogger.Instance);
            zip.AddFile("Trip/", first);
            zip.AddFile("Trip/", second);
            zip.AddFile("Trip/Day 1/", first);
            zip.AddFile("Trip/", Path.Combine(dir.FullName, "gone.jpg"));

            Assert.Equal((3, 16L, 1), zip.GetAvailableFiles());

            using var output = new MemoryStream();
            await zip.WriteAsync(output, TestContext.Current.CancellationToken);

            output.Position = 0;
            using var archive = new ZipArchive(output);
            Assert.Equal(
                ["Trip/IMG.jpg", "Trip/img (2).jpg", "Trip/Day 1/IMG.jpg", ZipDownloadHelper.SkippedListName],
                archive.Entries.Select(e => e.FullName));
            Assert.Equal("second", Read(archive.Entries[1]));
            Assert.Contains("Trip/gone.jpg", Read(archive.Entries[3]), StringComparison.Ordinal);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void AddUnknownFiles_AddsPhotosNamedLikeAVideoAndCountsOthers()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            string[] names = ["VID_1.mp4", "VID_1.jpg", "VID_10.HEIC", "cover.jpg", "notes.docx", ".hidden.jpg", "Thumbs.db", "Private.mp4", "Private.jpg"];
            foreach (var name in names)
            {
                File.WriteAllText(Path.Combine(dir.FullName, name), name);
            }

            var zip = new ZipDownloadHelper(NullLogger.Instance);
            zip.AddUnknownFiles(
                "Trip/",
                dir.FullName,
                new HashSet<string> { Path.Combine(dir.FullName, "VID_1.mp4") },
                () => [Path.Combine(dir.FullName, "Private.mp4")]);

            Assert.Equal(["Trip/cover.jpg", "Trip/VID_1.jpg", "Trip/VID_10.HEIC"], zip.Files.Select(f => f.EntryName));
            Assert.Equal(1, zip.SkippedCount);
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [Fact]
    public void GetSubfolder_KeepsFoldersBelowTheParent()
    {
        var root = Path.Combine(Path.GetTempPath(), "Movies");
        var other = Path.Combine(Path.GetTempPath(), "More movies");
        var zip = new ZipDownloadHelper(NullLogger.Instance);
        string Get(params string[] path) => zip.GetSubfolder("Movies/", [root, other], Path.Combine(path));

        Assert.Equal("Movies/", Get(root, "Film.mkv"));
        Assert.Equal("Movies/Film/", Get(root, "Film", "Film.mkv"));
        Assert.Equal("Movies/Film/", Get(root, "Film", "Film 2.mkv"));
        Assert.Equal("Movies/Film (2)/", Get(other, "Film", "Film.mkv"));
        Assert.Equal("Movies/A/B/", Get(root, "A", "B", "Film.mkv"));
        Assert.Equal("Movies/", Get(Path.GetTempPath(), "Elsewhere", "Film.mkv"));
    }

    private static string Read(ZipArchiveEntry entry)
    {
        using var reader = new StreamReader(entry.Open());
        return reader.ReadToEnd();
    }
}
