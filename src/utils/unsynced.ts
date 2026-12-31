import { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';
import type { ItemFilter } from '@jellyfin/sdk/lib/generated-client/models/item-filter';
import type { ItemSortBy } from '@jellyfin/sdk/lib/generated-client/models/item-sort-by';
import type { UserDto } from '@jellyfin/sdk/lib/generated-client/models/user-dto';

import { canOrganizeFiles } from 'components/files/fileApi';
import type { LibraryViewSettings } from 'types/library';
import { LibraryTab } from 'types/libraryTab';

// The SDK doesn't know these additions of this server

/** Shows only uploads that are not in the library yet. */
export const UNSYNCED_FILTER = 'IsUnsynced' as ItemFilter;

/** Puts uploads that are not in the library yet before everything else, the newest first. */
const UNSYNCED_ORDER = 'Unsynced' as ItemSortBy;

/** Whether a tab of a library can show uploads. */
export const isUploadsTab = (viewType?: LibraryTab, collectionType?: CollectionType) => (
    collectionType === CollectionType.Homevideos
    && !!viewType
    && [ LibraryTab.Folders, LibraryTab.Photos, LibraryTab.PhotoAlbums, LibraryTab.Videos ].includes(viewType)
);

/** Whether the settings only show uploads that are not in the library yet. */
export const isOnlyUnsynced = (viewSettings?: LibraryViewSettings) => (
    !!viewSettings?.Filters?.Status?.includes(UNSYNCED_FILTER)
);

/** Adds the order of uploads to the order that the user chose. */
export const withUnsyncedFirst = (sortBy: ItemSortBy[]) => [ UNSYNCED_ORDER, ...sortBy ];

/** Whether a user has a list of uploads that are not in the library yet. */
export const canSeeWaitingUploads = (user?: UserDto) => (
    !!user?.Policy?.IsAdministrator
    || !!(user?.Policy as { EnableContentUploading?: boolean } | undefined)?.EnableContentUploading
    || canOrganizeFiles(user)
);
