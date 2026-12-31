using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MediaBrowser.Controller.Entities;

namespace MediaBrowser.Controller.Persistence;

/// <summary>
/// Provides item persistence operations (save, delete, update).
/// </summary>
public interface IItemPersistenceService
{
    /// <summary>
    /// Deletes items by their IDs.
    /// </summary>
    /// <param name="ids">The IDs to delete.</param>
    void DeleteItem(params IReadOnlyList<Guid> ids);

    /// <summary>
    /// Saves items to the database.
    /// </summary>
    /// <param name="items">The items to save.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    void SaveItems(IReadOnlyList<BaseItem> items, CancellationToken cancellationToken);

    /// <summary>
    /// Saves image info for an item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task SaveImagesAsync(BaseItem item, CancellationToken cancellationToken = default);

    /// <summary>
    /// Reattaches user data entries to the correct item.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    Task ReattachUserDataAsync(BaseItem item, CancellationToken cancellationToken);

    /// <summary>
    /// Gives items of files that were moved their new IDs and paths. Everything that belongs to the items stays with them.
    /// </summary>
    /// <param name="moves">The items.</param>
    /// <returns>The IDs of the playlists and collections that have one of the items.</returns>
    IReadOnlyList<Guid> MoveItems(IReadOnlyList<ItemMove> moves);

    /// <summary>
    /// Finds the items of a file or folder and everything in it.
    /// </summary>
    /// <param name="path">The path.</param>
    /// <param name="isFolder">Whether to look for more in it.</param>
    /// <returns>The IDs, the one of the path itself first.</returns>
    IReadOnlyList<Guid> GetIdsByPath(string path, bool isFolder);

    /// <summary>
    /// Gets what users did with items, to restore it when the files come back.
    /// </summary>
    /// <param name="ids">The items.</param>
    /// <returns>The items that have something to save.</returns>
    IReadOnlyList<SavedItem> GetSavedItems(IReadOnlyList<Guid> ids);

    /// <summary>
    /// Updates inherited values.
    /// </summary>
    void UpdateInheritedValues();
}
