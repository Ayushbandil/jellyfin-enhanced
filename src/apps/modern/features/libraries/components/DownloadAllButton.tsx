import FileDownload from '@mui/icons-material/FileDownload';
import Button from '@mui/material/Button';
import React, { type FC, useCallback } from 'react';

import globalize from 'lib/globalize';
import { downloadAsZip } from 'scripts/zipDownload';
import type { ItemDto } from 'types/base/models/item-dto';

interface DownloadAllButtonProps {
    item: ItemDto
}

const DownloadAllButton: FC<DownloadAllButtonProps> = ({ item }) => {
    const onClick = useCallback(() => {
        downloadAsZip({
            itemIds: [ item.Id || '' ],
            serverId: item.ServerId || '',
            name: item.Name || undefined
        }).catch(err => {
            console.error('[DownloadAllButton] failed to download', err);
        });
    }, [ item ]);

    return (
        <Button
            title={globalize.translate('DownloadAll')}
            onClick={onClick}
        >
            <FileDownload />
        </Button>
    );
};

export default DownloadAllButton;
