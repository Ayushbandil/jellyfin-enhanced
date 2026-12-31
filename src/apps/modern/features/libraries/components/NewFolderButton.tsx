import CreateNewFolder from '@mui/icons-material/CreateNewFolder';
import Button from '@mui/material/Button';
import React, { type FC, useCallback } from 'react';

import globalize from 'lib/globalize';
import type { ItemDto } from 'types/base/models/item-dto';

/** Makes a folder in a library. It is only there for users who can organize files. */
const NewFolderButton: FC<{ item: ItemDto }> = ({ item }) => {
    const onClick = useCallback(() => {
        import('components/files/fileManager')
            .then(({ createFolder }) => createFolder({ Id: item.Id ?? '', Name: item.Name ?? '', ServerId: item.ServerId ?? '' }))
            .catch(err => {
                console.error('[NewFolderButton] failed to make a folder', err);
            });
    }, [ item ]);

    return (
        <Button className='btnNewFolder' title={globalize.translate('FilesNewFolder')} onClick={onClick}>
            <CreateNewFolder />
        </Button>
    );
};

export default NewFolderButton;
