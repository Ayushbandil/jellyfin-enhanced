import CloudUpload from '@mui/icons-material/CloudUpload';
import Button from '@mui/material/Button';
import type { UserDto } from '@jellyfin/sdk/lib/generated-client/models/user-dto';
import React, { type FC, type MouseEvent, useCallback, useEffect, useState } from 'react';

import { uploadManager } from 'components/uploads/uploadManager';
import globalize from 'lib/globalize';
import type { ItemDto } from 'types/base/models/item-dto';
import Events, { type Event } from 'utils/events';
import { queryClient } from 'utils/query/queryClient';

interface UploadButtonProps {
    item: ItemDto
    user?: UserDto
}

type UploadFolderInfo = NonNullable<Awaited<ReturnType<typeof uploadManager.getFolderInfo>>>;

/** Uploads into a library. It is only visible to users who can do that. */
const UploadButton: FC<UploadButtonProps> = ({ item, user }) => {
    const [ info, setInfo ] = useState<UploadFolderInfo | null>(null);

    useEffect(() => {
        let isCurrent = true;
        setInfo(null);
        uploadManager.getFolderInfo(item, user).then(result => {
            if (!isCurrent) return;
            setInfo(result);
            uploadManager.setDropTarget(item, result ?? undefined);
        }).catch(err => {
            console.error('[UploadButton] failed to get the upload limits', err);
        });

        return () => {
            isCurrent = false;
            uploadManager.clearDropTarget(item);
        };
    }, [ item, user ]);

    useEffect(() => {
        const onShown = (_e: Event, folderId: string) => {
            if (folderId === item.Id) void queryClient.invalidateQueries({ queryKey: [ 'User', user?.Id, 'Items' ] });
        };

        Events.on(uploadManager, 'uploadsshown', onShown);
        return () => {
            Events.off(uploadManager, 'uploadsshown', onShown);
        };
    }, [ item.Id, user?.Id ]);

    const onClick = useCallback((e: MouseEvent<HTMLButtonElement>) => {
        if (!info) return;
        uploadManager.pick(item, info, e.currentTarget).catch(err => {
            console.error('[UploadButton] failed to pick files', err);
        });
    }, [ info, item ]);

    if (!info) return null;

    return (
        <Button
            variant='contained'
            className='btnUpload'
            title={globalize.translate('Upload')}
            onClick={onClick}
        >
            <CloudUpload />
        </Button>
    );
};

export default UploadButton;
