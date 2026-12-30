import { ItemFilter } from '@jellyfin/sdk/lib/generated-client/models/item-filter';
import { MediaType } from '@jellyfin/sdk/lib/generated-client/models/media-type';
import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';
import FileDownload from '@mui/icons-material/FileDownload';
import Button from '@mui/material/Button';
import React, { type FC, useCallback } from 'react';

import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';
import { downloadAsZip } from 'scripts/zipDownload';
import type { ItemDto } from 'types/base/models/item-dto';
import { LibraryTab } from 'types/libraryTab';

interface DownloadAllButtonProps {
    item: ItemDto
    viewType: LibraryTab
}

/** Tabs that show a part of the library. The others show all of it. */
const PARTS: Partial<Record<LibraryTab, { label: string, mediaType?: MediaType }>> = {
    [LibraryTab.Photos]: { label: 'Photos', mediaType: MediaType.Photo },
    [LibraryTab.Videos]: { label: 'HeaderVideos', mediaType: MediaType.Video },
    [LibraryTab.PhotoAlbums]: { label: 'HeaderAllFolders' }
};

/** Downloads everything that the tab shows. */
const DownloadAllButton: FC<DownloadAllButtonProps> = ({ item, viewType }) => {
    const { api, user } = useApi();

    const onClick = useCallback(async () => {
        const part = PARTS[viewType];
        let itemIds: string[] = [ item.Id || '' ];

        try {
            if (viewType === LibraryTab.PhotoAlbums && api) {
                // The other folders are inside these
                const { data } = await getLibraryApi(api).getItems({
                    userId: user?.Id,
                    parentId: item.Id || undefined,
                    filters: [ ItemFilter.IsFolder ]
                });
                itemIds = data.Items?.map(({ Id }) => Id || '') ?? [];
                if (!itemIds.length) return;
            }

            await downloadAsZip({
                itemIds,
                serverId: item.ServerId || '',
                name: part ? `${item.Name}: ${globalize.translate(part.label)}` : item.Name || undefined,
                mediaType: part?.mediaType
            });
        } catch (err) {
            console.error('[DownloadAllButton] failed to download', err);
        }
    }, [ api, item, user?.Id, viewType ]);

    return (
        <Button
            title={globalize.translate('DownloadAll')}
            // eslint-disable-next-line @typescript-eslint/no-misused-promises
            onClick={onClick}
        >
            <FileDownload />
        </Button>
    );
};

export default DownloadAllButton;
