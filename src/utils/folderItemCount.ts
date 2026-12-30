import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';

interface FolderItem {
    Type?: string | null;
    RecursiveItemCount?: number | null;
}

/**
 * Gets the number of photos, videos and other files in a folder, including its subfolders.
 * @param item The item.
 * @returns The count, or undefined if the item is no plain folder or photo album, or was loaded without it.
 */
export const getFolderItemCount = (item: FolderItem): number | undefined => {
    if (item.Type !== BaseItemKind.Folder && item.Type !== BaseItemKind.PhotoAlbum) return undefined;

    return item.RecursiveItemCount ?? undefined;
};
