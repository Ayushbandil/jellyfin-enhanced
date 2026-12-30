import type { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';
import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';

import type { LibraryViewSettings, ParentId } from 'types/library';
import { LibraryTab } from 'types/libraryTab';
import { isOnlyUnsynced, isUploadsTab, UNSYNCED_FILTER, withUnsyncedFirst } from 'utils/unsynced';

/** How many items before and after the page can be reached in the gallery. */
const MARGIN = 300;
/** More than any page shows. */
const MAX_PAGE_SIZE = 500;

const ITEM_TYPES: Partial<Record<LibraryTab, BaseItemKind>> = {
    [LibraryTab.Photos]: BaseItemKind.Photo,
    [LibraryTab.Videos]: BaseItemKind.Video
};

/**
 * Describes the photos and videos of a view, so that the gallery has the same items in the same order.
 * @returns The query, or undefined if the gallery should show the folder of the item.
 */
export function getGalleryQuery(
    settings: LibraryViewSettings,
    viewType?: LibraryTab,
    parentId?: ParentId,
    collectionType?: CollectionType
) {
    if (!viewType || !parentId || !isUploadsTab(viewType, collectionType)) return;

    const itemType = ITEM_TYPES[viewType];
    const onlyUnsynced = isOnlyUnsynced(settings);
    const query = {
        ParentId: parentId,
        SortBy: withUnsyncedFirst(settings.SortBy).join(','),
        SortOrder: settings.SortOrder,
        ...(onlyUnsynced && { Recursive: true, Filters: UNSYNCED_FILTER })
    };
    if (!itemType) return query;

    // These views contain the whole library, so only a part of it is loaded
    const startIndex = settings.StartIndex ?? 0;
    const first = Math.max(startIndex - MARGIN, 0);
    return {
        ...query,
        Recursive: true,
        IncludeItemTypes: itemType,
        StartIndex: first,
        Limit: startIndex - first + MAX_PAGE_SIZE + MARGIN
    };
}
