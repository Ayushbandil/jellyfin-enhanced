import type { BaseItemDto } from '@jellyfin/sdk/lib/generated-client/models/base-item-dto';
import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';
import { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';

import { LibraryTab } from 'types/libraryTab';

/** Containers that do not hold files of their own. */
const EXCLUDED_TYPES: BaseItemKind[] = [
    BaseItemKind.Channel,
    BaseItemKind.ChannelFolderItem,
    BaseItemKind.MusicArtist
];

/**
 * Checks if everything inside an item can be downloaded at once.
 * This is true for every kind of folder and library unless it is excluded, so new library types work by default.
 */
export function isDownloadableContainer(item?: BaseItemDto | null): boolean {
    return !!item?.IsFolder
        && !(item.Type && EXCLUDED_TYPES.includes(item.Type))
        && item.CollectionType !== CollectionType.Livetv;
}

/** Tabs that list something else than the contents of the library, and the library type where they are the contents. */
const OTHER_TABS: Partial<Record<LibraryTab, CollectionType | null>> = {
    [LibraryTab.Collections]: CollectionType.Boxsets,
    [LibraryTab.Favorites]: null,
    [LibraryTab.Playlists]: CollectionType.Playlists
};

/** Checks if a library tab shows the contents of the library. New tabs do by default. */
export function isLibraryContentTab(tab: LibraryTab, collectionType?: CollectionType | null): boolean {
    return !(tab in OTHER_TABS) || (!!collectionType && OTHER_TABS[tab] === collectionType);
}
