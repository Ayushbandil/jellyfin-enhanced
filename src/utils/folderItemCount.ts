import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';

interface FolderItem {
    Type?: string | null;
    RecursiveItemCount?: number | null;
}

/** Everything that contains photos, videos, films or episodes, so that the number means the same everywhere. */
const COUNTED_TYPES: (string | null | undefined)[] = [
    BaseItemKind.BoxSet,
    BaseItemKind.CollectionFolder,
    BaseItemKind.Folder,
    BaseItemKind.PhotoAlbum,
    BaseItemKind.Playlist,
    BaseItemKind.Season,
    BaseItemKind.Series
];

/**
 * Gets the number of files in a folder, library, show, collection or playlist, including everything below it.
 * @param item The item.
 * @returns The count, or undefined if the item shows no total, or was loaded without it.
 */
export const getFolderItemCount = (item: FolderItem): number | undefined => {
    if (!COUNTED_TYPES.includes(item.Type)) return undefined;

    // The libraries of collections and playlists have no files of their own
    if (item.Type === BaseItemKind.CollectionFolder && !item.RecursiveItemCount) return undefined;

    return item.RecursiveItemCount ?? undefined;
};
