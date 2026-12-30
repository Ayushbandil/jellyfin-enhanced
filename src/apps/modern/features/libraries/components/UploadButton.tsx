import CloudUpload from '@mui/icons-material/CloudUpload';
import Button from '@mui/material/Button';
import type { UserDto } from '@jellyfin/sdk/lib/generated-client/models/user-dto';
import React, { type FC, type MouseEvent, useCallback, useEffect, useState } from 'react';

import { uploadManager } from 'components/uploads/uploadManager';
import globalize from 'lib/globalize';
import type { ItemDto } from 'types/base/models/item-dto';
import Events, { type Event } from 'utils/events';
import { queryClient } from 'utils/query/queryClient';

type UploadFolderInfo = NonNullable<Awaited<ReturnType<typeof uploadManager.getFolderInfo>>>;

/** Finds out if the user can upload into a library, and lets files be dropped there. */
export const useUploadInfo = (item?: ItemDto, user?: UserDto) => {
    const [ info, setInfo ] = useState<UploadFolderInfo | null>(null);

    useEffect(() => {
        setInfo(null);
        if (!item) return;

        let isCurrent = true;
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
        if (!item) return;

        const onShown = (_e: Event, folderId: string) => {
            if (folderId === item.Id) void queryClient.invalidateQueries({ queryKey: [ 'User', user?.Id, 'Items' ] });
        };

        Events.on(uploadManager, 'uploadsshown', onShown);
        return () => {
            Events.off(uploadManager, 'uploadsshown', onShown);
        };
    }, [ item, user?.Id ]);

    return info;
};

interface UploadButtonProps {
    item: ItemDto
    info: UploadFolderInfo
}

/** Uploads into a library. It is only there for users who can do that. */
const UploadButton: FC<UploadButtonProps> = ({ item, info }) => {
    const onClick = useCallback((e: MouseEvent<HTMLButtonElement>) => {
        uploadManager.pick(item, info, e.currentTarget).catch(err => {
            console.error('[UploadButton] failed to pick files', err);
        });
    }, [ info, item ]);

    return (
        <Button
            className='btnUpload'
            title={globalize.translate('Upload')}
            onClick={onClick}
        >
            <CloudUpload />
        </Button>
    );
};

export default UploadButton;
