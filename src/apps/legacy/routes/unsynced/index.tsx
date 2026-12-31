import ContentCopy from '@mui/icons-material/ContentCopy';
import DriveFileMove from '@mui/icons-material/DriveFileMove';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import { useQuery } from '@tanstack/react-query';
import { isAxiosError } from 'axios';
import React, { type FC, useCallback, useState } from 'react';
import { Link } from 'react-router-dom';

import Loading from 'components/loading/LoadingComponent';
import Page from 'components/Page';
import toast from 'components/toast/toast';
import { ItemAction } from 'constants/itemAction';
import ItemsContainer from 'elements/emby-itemscontainer/ItemsContainer';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';
import { copy } from 'scripts/clipboard';
import datetime from 'scripts/datetime';
import { getReadableSize } from 'utils/file';
import { UNSYNCED_FILTER } from 'utils/unsynced';

import './unsynced.scss';

/** Files of a folder that show at first, so that thousands of them do not slow down the page. */
const MAX_FILES = 20;

interface WaitingFile {
    Key: string
    Id?: string | null
    Name: string
    Uploader: string
    Size: number
    Uploaded: string
    Type?: string | null
    MediaType?: string | null
    HasImage: boolean
}

interface WaitingFolder {
    Id?: string | null
    Name: string
    Library?: string | null
    Path?: string | null
    IsNew: boolean
    CanMove: boolean
    Sources: { Uploader: string, Path: string }[]
    Files: WaitingFile[]
}

interface WaitingUploads {
    Folders: WaitingFolder[]
    OtherFiles: number
}

const getHelp = (isAdministrator?: boolean) => (isAdministrator ? 'UnsyncedPageHelpAdmin' : 'UnsyncedPageHelp');

const isNotAllowed = (error: unknown) => isAxiosError(error) && error.response?.status === 403;

const CopyPath: FC<{ label: string, note?: string, path: string }> = ({ label, note, path }) => {
    const onClick = useCallback(() => {
        copy(path)
            .then(() => toast(globalize.translate('Copied')))
            .catch(() => toast(globalize.translate('CopyFailed')));
    }, [ path ]);

    return (
        <div className='unsyncedPath'>
            <div className='unsyncedPathText'>
                <div className='secondary'>{label}{note && ` (${note})`}</div>
                <code dir='ltr'>{path}</code>
            </div>
            <IconButton color='inherit' title={globalize.translate('UnsyncedCopyPath', path)} onClick={onClick}>
                <ContentCopy />
            </IconButton>
        </div>
    );
};

const FileRow: FC<{ file: WaitingFile, serverId?: string | null }> = ({ file, serverId }) => {
    const { api } = useApi();
    const content = (
        <>
            {file.HasImage ? (
                <img
                    className='unsyncedImage'
                    src={api?.getUri(`/Items/${file.Id}/Images/Primary`, { fillWidth: 160, fillHeight: 160, quality: 90 })}
                    loading='lazy'
                    alt=''
                />
            ) : (
                <div className='unsyncedImage'>
                    <span className={`material-icons ${file.MediaType === 'Video' ? 'movie' : 'photo'}`} aria-hidden='true' />
                </div>
            )}
            <div className='listItemBody'>
                <div className='listItemBodyText unsyncedName'>{file.Name}</div>
                <div className='listItemBodyText secondary'>
                    {file.Uploader} · {datetime.toLocaleString(new Date(file.Uploaded), { dateStyle: 'medium', timeStyle: 'short' })} · {getReadableSize(file.Size)}
                </div>
                {!file.Id && (
                    <div className='listItemBodyText secondary'>{globalize.translate('UnsyncedNotListed')}</div>
                )}
            </div>
        </>
    );

    // For example the photo of a Live Photo, Jellyfin only lists its video
    if (!file.Id) return <div className='listItem listItem-border unsyncedFile' data-action='none'>{content}</div>;

    return (
        <button
            type='button'
            className='listItem listItem-border listItem-button itemAction unsyncedFile'
            data-action={ItemAction.Link}
            data-id={file.Id}
            data-serverid={serverId}
            data-type={file.Type}
            data-mediatype={file.MediaType}
            data-isfolder='false'
        >
            {content}
        </button>
    );
};

const moveUploads = (serverId: string, folders: WaitingFolder[]) => {
    const Keys = folders.filter(folder => folder.CanMove).flatMap(folder => folder.Files.map(file => file.Key));
    import('components/files/fileManager')
        .then(({ runFileJob }) => runFileJob(serverId, 'MoveUploads', { Keys }))
        .catch(err => {
            console.error('[UnsyncedPage] failed to move the uploads', err);
        });
};

const FolderSection: FC<{ folder: WaitingFolder, serverId?: string | null }> = ({ folder, serverId }) => {
    const [ isExpanded, setIsExpanded ] = useState(false);
    const onShowAll = useCallback(() => setIsExpanded(true), []);
    const onMove = useCallback(() => {
        if (serverId) moveUploads(serverId, [ folder ]);
    }, [ folder, serverId ]);
    const size = folder.Files.reduce((sum, file) => sum + file.Size, 0);
    const files = isExpanded ? folder.Files : folder.Files.slice(0, MAX_FILES);

    return (
        <div className='verticalSection unsyncedFolder'>
            <h2 className='sectionTitle'>
                {folder.Id ? (
                    <Link className='button-link' to={`/list?parentId=${folder.Id}&serverId=${serverId}`}>{folder.Name}</Link>
                ) : folder.Name}
            </h2>
            <div className='secondary'>
                {folder.Library && folder.Library !== folder.Name && `${folder.Library} · `}
                {globalize.translate('UnsyncedFiles', folder.Files.length)} · {getReadableSize(size)}
            </div>

            {folder.CanMove && (
                <Button className='unsyncedMove' variant='contained' startIcon={<DriveFileMove />} onClick={onMove}>
                    {globalize.translate('UnsyncedMove')}
                </Button>
            )}
            {folder.Sources.map(source => (
                <CopyPath key={source.Path} label={globalize.translate('UnsyncedFrom', source.Uploader)} path={source.Path} />
            ))}
            {folder.Path && (
                <CopyPath
                    label={globalize.translate('UnsyncedBelongs')}
                    note={folder.IsNew ? globalize.translate('UnsyncedNew') : undefined}
                    path={folder.Path}
                />
            )}

            <ItemsContainer
                className='vertical-list'
                isMultiSelectEnabled={false}
                galleryQuery={{ SortBy: 'Unsynced,SortName', SortOrder: 'Ascending', Filters: UNSYNCED_FILTER }}
            >
                {files.map(file => (
                    <FileRow key={`${file.Uploader}/${file.Name}`} file={file} serverId={serverId} />
                ))}
            </ItemsContainer>

            {files.length < folder.Files.length && (
                <Button onClick={onShowAll}>
                    {globalize.translate('UnsyncedShowAll', folder.Files.length)}
                </Button>
            )}
        </div>
    );
};

/** Lists the uploads that wait to be moved into the library by hand. */
const UnsyncedPage: FC = () => {
    const { api, user } = useApi();
    const { data, error, isPending, isError } = useQuery({
        queryKey: [ 'User', user?.Id, 'WaitingUploads' ],
        queryFn: async ({ signal }) => {
            const { data: uploads } = await api!.axiosInstance.get<WaitingUploads>(api!.getUri('/Uploads/Waiting'), {
                headers: { Authorization: api!.authorizationHeader },
                signal
            });
            return uploads;
        },
        // People move files in another window and come back
        staleTime: 0,
        refetchOnWindowFocus: 'always',
        enabled: !!api && !!user?.Id,
        retry: (count, err) => !isNotAllowed(err) && count < 2
    });

    const movable = data?.Folders.filter(folder => folder.CanMove) ?? [];
    const onMoveAll = useCallback(() => {
        if (user?.ServerId && data) moveUploads(user.ServerId, data.Folders);
    }, [ data, user?.ServerId ]);
    const help = movable.length ? 'UnsyncedPageHelpMove' : getHelp(user?.Policy?.IsAdministrator);

    return (
        <Page
            id='unsyncedPage'
            title={globalize.translate('Unsynced')}
            className='mainAnimatedPage libraryPage noSecondaryNavPage allLibraryPage'
            isMenuButtonEnabled
        >
            <div className='padded-left padded-right padded-bottom-page unsyncedContent'>
                {isPending && <Loading />}
                {isError && <p>{globalize.translate(isNotAllowed(error) ? 'UploadErrorNotAllowed' : 'UploadErrorUnavailable')}</p>}
                {data && (
                    <p>{globalize.translate(data.Folders.length || data.OtherFiles ? help : 'UnsyncedNone')}</p>
                )}
                {movable.length > 1 && (
                    <Button variant='contained' startIcon={<DriveFileMove />} onClick={onMoveAll}>
                        {globalize.translate('UnsyncedMoveAll')}
                    </Button>
                )}
                {data?.Folders.map(folder => (
                    <FolderSection
                        key={`${folder.Id}/${folder.Path || folder.Name}`}
                        folder={folder}
                        serverId={user?.ServerId}
                    />
                ))}
                {!!data?.OtherFiles && <p>{globalize.translate('UnsyncedOther', data.OtherFiles)}</p>}
            </div>
        </Page>
    );
};

export default UnsyncedPage;
