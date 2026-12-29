using System;
using Jellyfin.Data;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.IO;
using Moq;
using Xunit;

namespace Jellyfin.Controller.Tests.Entities;

/// <summary>
/// A library whose folder is inside the folder of another library.
/// </summary>
[Collection("LibraryManagerTests")]
public sealed class OverlappingLibraryAccessTests : IDisposable
{
    private readonly ILibraryManager _previousLibraryManager = BaseItem.LibraryManager;
    private readonly IFileSystem _previousFileSystem = BaseItem.FileSystem;
    private readonly CollectionFolder _outer = new() { Id = Guid.NewGuid(), Path = "/config/outer", PhysicalLocationsList = ["/config/outer", "/media"] };
    private readonly CollectionFolder _inner = new() { Id = Guid.NewGuid(), Path = "/config/inner", PhysicalLocationsList = ["/config/inner", "/media/trip"] };
    private readonly Folder _media = new() { Id = Guid.NewGuid(), Path = "/media" };

    public OverlappingLibraryAccessTests()
    {
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(x => x.AreEqual(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string a, string b) => string.Equals(a, b, StringComparison.Ordinal));
        fileSystem.Setup(x => x.ContainsSubPath(It.IsAny<string>(), It.IsAny<string>()))
            .Returns((string parent, string path) => path.StartsWith(parent + "/", StringComparison.Ordinal));
        BaseItem.FileSystem = fileSystem.Object;

        var root = new UserRootFolder { Id = Guid.NewGuid(), Path = "/config" };
        root.Children = [_outer, _inner];

        var libraryManager = new Mock<ILibraryManager>();
        libraryManager.Setup(x => x.GetUserRootFolder()).Returns(root);
        libraryManager.Setup(x => x.GetItemById(_media.Id)).Returns(_media);

        // The parent chain of everything below /media leads to the outer library only
        libraryManager.Setup(x => x.GetCollectionFolders(It.IsAny<BaseItem>())).Returns([_outer]);
        BaseItem.LibraryManager = libraryManager.Object;
    }

    [Theory]
    [InlineData("/media/trip", true)]
    [InlineData("/media/trip/photo.jpg", true)]
    [InlineData("/media/trip2/photo.jpg", false)]
    [InlineData("/media/other/photo.jpg", false)]
    public void IsVisibleStandalone_OnlyInnerLibraryEnabled_ShowsOnlyItsItems(string path, bool expected)
    {
        var user = CreateUser(_inner.Id);

        Assert.Equal(expected, CreateItem(path).IsVisibleStandalone(user));
    }

    [Fact]
    public void IsVisibleStandalone_OuterLibraryEnabled_ShowsEverything()
    {
        var user = CreateUser(_outer.Id);

        Assert.True(CreateItem("/media/trip/photo.jpg").IsVisibleStandalone(user));
        Assert.True(CreateItem("/media/other/photo.jpg").IsVisibleStandalone(user));
    }

    [Fact]
    public void IsVisibleStandalone_NoLibraryEnabled_ShowsNothing()
    {
        Assert.False(CreateItem("/media/trip/photo.jpg").IsVisibleStandalone(CreateUser()));
    }

    public void Dispose()
    {
        BaseItem.LibraryManager = _previousLibraryManager;
        BaseItem.FileSystem = _previousFileSystem;
    }

    private Folder CreateItem(string path)
        => new() { Id = Guid.NewGuid(), Path = path, ParentId = _media.Id };

    private static User CreateUser(params Guid[] enabledFolders)
    {
        var user = new User("user", "auth", "reset");
        user.AddDefaultPermissions();
        user.AddDefaultPreferences();
        user.SetPermission(PermissionKind.EnableAllFolders, false);
        user.SetPreference(PreferenceKind.EnabledFolders, enabledFolders);
        return user;
    }
}
