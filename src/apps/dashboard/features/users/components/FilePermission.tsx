import type { UserPolicy } from '@jellyfin/sdk/lib/generated-client/models/user-policy';
import React, { type FC, useEffect, useRef } from 'react';

import CheckBoxElement from 'elements/CheckBoxElement';
import globalize from 'lib/globalize';

import { loadFilePolicy, updateFilePermission } from '../utils/filePolicy';

/** Libraries that are only lists and have no files of their own. */
const LISTS = [ 'boxsets', 'playlists' ];

interface FilePermissionProps {
    folders: { Id?: string, Name?: string | null, CollectionType?: string | null }[]
    policy?: UserPolicy
}

/** What a user can do with the files in libraries. Everything is off for a new user. */
const FilePermission: FC<FilePermissionProps> = ({ folders, policy }) => {
    const element = useRef<HTMLDivElement>(null);

    useEffect(() => {
        if (element.current) loadFilePolicy(element.current, (policy ?? {}) as UserPolicy);
    }, [ folders, policy ]);

    useEffect(() => {
        const container = element.current;
        if (!container) return;

        const onChange = () => updateFilePermission(container);
        container.addEventListener('change', onChange);
        return () => container.removeEventListener('change', onChange);
    }, []);

    return (
        <div ref={element} className='verticalSection filePermission'>
            <h2 className='checkboxListLabel'>
                {globalize.translate('HeaderFileManagement')}
            </h2>
            <div className='checkboxList paperList' style={{ padding: '.5em 1em' }}>
                <CheckBoxElement className='chkFileOrganizing' title='OptionFileOrganizing' />
                <CheckBoxElement className='chkFileDeletion' title='OptionFileDeletion' />
                <CheckBoxElement className='chkFileErasing' title='OptionFileErasing' />
            </div>
            <div className='fieldDescription'>
                {globalize.translate('OptionFileManagementHelp')}
            </div>
            <div className='fileLibraries hide'>
                <h3 className='checkboxListLabel'>
                    {globalize.translate('HeaderFileLibraries')}
                </h3>
                <div className='checkboxList paperList' style={{ padding: '.5em 1em' }}>
                    <CheckBoxElement className='chkFileAllFolders' title='OptionFileAllLibraries' />
                    <div className='fileFolders'>
                        {folders.filter(({ CollectionType }) => !LISTS.includes(CollectionType ?? '')).map(({ Id, Name }) => (
                            <CheckBoxElement key={Id} className='chkFileFolder' itemId={Id} itemName={Name} />
                        ))}
                    </div>
                </div>
            </div>
        </div>
    );
};

export default FilePermission;
