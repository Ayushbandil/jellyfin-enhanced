using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Jellyfin.Data;
using Jellyfin.Data.Enums;
using Jellyfin.Database.Implementations.Entities;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Library;

/// <summary>
/// Decides who can change files in libraries. Administrators don't get this automatically.
/// </summary>
public static class FilePermissions
{
    /// <summary>Gets the libraries that a file or folder is in. With a library inside another one, there are several.</summary>
    /// <param name="path">The path. An upload counts for the place where it is shown.</param>
    /// <param name="libraries">All libraries.</param>
    /// <returns>The libraries.</returns>
    public static IEnumerable<CollectionFolder> GetLibraries(string? path, IEnumerable<Folder> libraries)
    {
        if (string.IsNullOrEmpty(path))
        {
            return [];
        }

        path = UploadOverlay.ToLibraryPath(path);
        return libraries.OfType<CollectionFolder>().Where(l => l.CollectionType is not (CollectionType.boxsets or CollectionType.playlists) && GetLocations(l).Any(p => UploadOverlay.IsSameOrUnder(path, p)));
    }

    /// <summary>Whether a file or folder is in a library.</summary>
    /// <param name="path">The path.</param>
    /// <param name="libraries">All libraries.</param>
    /// <returns>True if it is.</returns>
    public static bool IsInLibrary(string? path, IEnumerable<Folder> libraries) => GetLibraries(path, libraries).Any();

    /// <summary>Whether a user has a permission for a file or folder. Whether the user can see it has to be checked as well.</summary>
    /// <param name="user">The user.</param>
    /// <param name="permission">The permission.</param>
    /// <param name="path">The path.</param>
    /// <param name="libraries">All libraries.</param>
    /// <returns>True if the user has it.</returns>
    public static bool IsAllowed(User user, PermissionKind permission, string? path, IEnumerable<Folder> libraries)
    {
        if (!user.HasPermission(permission))
        {
            return false;
        }

        var chosen = user.GetPreferenceValues<Guid>(PreferenceKind.FileManagementFolders);
        return GetLibraries(path, libraries).Any(l => chosen.Length == 0 || chosen.Contains(l.Id));
    }

    /// <summary>Whether a path is the main folder of a library, or a folder that has one in it.</summary>
    /// <param name="path">The path.</param>
    /// <param name="libraries">All libraries.</param>
    /// <returns>True if it must stay as it is.</returns>
    public static bool IsProtected(string path, IEnumerable<Folder> libraries)
        => libraries.OfType<CollectionFolder>().SelectMany(GetLocations).Any(p => UploadOverlay.IsSameOrUnder(p, Path.TrimEndingDirectorySeparator(path)));

    /// <summary>Whether a user can rename and move something, or make folders in it.</summary>
    /// <param name="user">The user.</param>
    /// <param name="item">The photo, video or folder.</param>
    /// <param name="libraries">All libraries.</param>
    /// <returns>True if the user can.</returns>
    public static bool CanOrganize(User user, BaseItem item, IReadOnlyCollection<Folder> libraries)
    {
        if (item is CollectionFolder library)
        {
            return IsForPhotos(library) && GetLocations(library).Any(p => IsAllowed(user, PermissionKind.EnableFileOrganizing, p, libraries));
        }

        return IsPhotoOrFolder(item)
            && IsAllowed(user, PermissionKind.EnableFileOrganizing, item.Path, libraries)
            && GetLibraries(item.Path, libraries).Any(IsForPhotos);
    }

    /// <summary>Whether something can be renamed and moved. Jellyfin recognizes films and shows by their names and folders, so those stay.</summary>
    /// <param name="item">The item.</param>
    /// <returns>True for photos, home videos and folders.</returns>
    public static bool IsPhotoOrFolder(BaseItem item)
        => item.GetType() == typeof(Folder) || item is PhotoAlbum or Photo || item.GetType() == typeof(Video);

    /// <summary>Whether a library is for photos and home videos.</summary>
    /// <param name="library">The library.</param>
    /// <returns>True if it is.</returns>
    public static bool IsForPhotos(CollectionFolder library) => library.CollectionType is CollectionType.homevideos or CollectionType.photos;

    /// <summary>Gets the folders of a library.</summary>
    /// <param name="library">The library.</param>
    /// <returns>The folders.</returns>
    public static IEnumerable<string> GetLocations(CollectionFolder library)
        => library.PhysicalLocations.Where(p => !string.IsNullOrEmpty(p) && p != library.Path).Select(p => Path.TrimEndingDirectorySeparator(p));
}
