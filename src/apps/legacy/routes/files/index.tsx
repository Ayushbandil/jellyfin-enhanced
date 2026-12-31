import Button from '@mui/material/Button';
import Checkbox from '@mui/material/Checkbox';
import FormControlLabel from '@mui/material/FormControlLabel';
import Tab from '@mui/material/Tab';
import Tabs from '@mui/material/Tabs';
import { useQuery } from '@tanstack/react-query';
import React, { type ChangeEvent, type FC, type SyntheticEvent, useCallback, useMemo, useState } from 'react';
import { Link } from 'react-router-dom';

import {
    canSeeDeletedFiles, type DeletedFile, type DeletedFiles, type FileEntry, type FileOperation, type FileOperationKind, getFileError, requestFiles
} from 'components/files/fileApi';
import { describeOperation, eraseFiles, runFileJob, undoOperation } from 'components/files/fileManager';
import Loading from 'components/loading/LoadingComponent';
import Page from 'components/Page';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';
import datetime from 'scripts/datetime';
import { getReadableSize } from 'utils/file';

import './files.scss';

/** Rows that show at first, so that thousands of them do not slow down the page. */
const PAGE_SIZE = 100;

/** Files of one change that show in the history. */
const MAX_ENTRIES = 3;

const formatTime = (time: string) => datetime.toLocaleString(new Date(time), { dateStyle: 'medium', timeStyle: 'short' });
const formatSize = (bytes: number) => (bytes > 0 ? getReadableSize(bytes) : '0 Bytes');
const formatFiles = (count: number) => globalize.translate(count === 1 ? 'FilesCountOne' : 'FilesCount', count);

const useFiles = <T, >(path: string, isEnabled = true) => {
    const { api, user } = useApi();
    const serverId = user?.ServerId ?? '';
    return useQuery({
        queryKey: [ 'Files', user?.Id, path ],
        queryFn: () => requestFiles<T>(serverId, 'GET', path),
        staleTime: 0,
        refetchOnWindowFocus: 'always',
        retry: 1,
        enabled: isEnabled && !!api && !!serverId
    });
};

interface DeletedRowProps {
    file: DeletedFile
    isSelected: boolean
    onSelect: (id: string) => void
    onPutBack?: (ids: string[]) => void
}

const DeletedRow: FC<DeletedRowProps> = ({ file, isSelected, onSelect, onPutBack }) => {
    const onChange = useCallback(() => onSelect(file.Id), [ file.Id, onSelect ]);
    const onClick = useCallback(() => onPutBack?.([ file.Id ]), [ file.Id, onPutBack ]);

    return (
        <div className='listItem listItem-border fileRow'>
            <Checkbox checked={isSelected} disabled={!file.IsAvailable} onChange={onChange} slotProps={{ input: { 'aria-label': file.Name } }} />
            <span className={`material-icons fileIcon ${file.IsFolder ? 'folder' : 'insert_drive_file'}`} aria-hidden='true' />
            <div className='fileText'>
                <div className='fileName'>{file.Name}</div>
                <div className='secondary'>{file.Place}</div>
                <div className='secondary'>
                    {formatTime(file.Time)} {globalize.translate('FilesBy', file.User)}
                    {file.IsFolder && ` · ${formatFiles(file.Files)}`} · {formatSize(file.Bytes)}
                </div>
                {file.IsOriginal && <div className='secondary'>{globalize.translate('FilesOriginal')}</div>}
                {!file.IsAvailable && <div className='secondary'>{globalize.translate('FilesNoDrive')}</div>}
            </div>
            {onPutBack && !file.IsOriginal && file.IsAvailable && (
                <Button className='btnPutBack' variant='text' onClick={onClick}>{globalize.translate('FilesPutBack')}</Button>
            )}
        </div>
    );
};

/** What is in Jellyfin Deleted. */
const DeletedList: FC = () => {
    const { user } = useApi();
    const serverId = user?.ServerId ?? '';
    const { data, error, isPending } = useFiles<DeletedFiles>('Deleted');
    const [ selection, setSelection ] = useState<string[]>([]);
    const [ count, setCount ] = useState(PAGE_SIZE);

    const files = data?.Files ?? [];
    const available = files.filter(file => file.IsAvailable);
    // The list can change while something is selected
    const selected = available.filter(file => selection.includes(file.Id));
    const returnable = selected.filter(file => !file.IsOriginal);

    const onSelect = useCallback((id: string) => {
        setSelection(ids => (ids.includes(id) ? ids.filter(other => other !== id) : [ ...ids, id ]));
    }, []);
    const onSelectAll = useCallback((_e: ChangeEvent<HTMLInputElement>, isChecked: boolean) => {
        setSelection(isChecked ? (data?.Files ?? []).filter(file => file.IsAvailable).map(file => file.Id) : []);
    }, [ data ]);
    const onShowMore = useCallback(() => setCount(value => value + PAGE_SIZE), []);
    const putBack = useCallback((ids: string[]) => {
        runFileJob(serverId, 'Deleted/PutBack', { Ids: ids }).catch(err => {
            console.error('[FilesPage] failed to put files back', err);
        });
    }, [ serverId ]);
    const onPutBack = () => putBack(returnable.map(file => file.Id));
    const onErase = () => {
        eraseFiles(
            serverId,
            selected.map(file => file.Id),
            selected.reduce((sum, file) => sum + file.Files, 0),
            selected.reduce((sum, file) => sum + file.Bytes, 0)
        ).catch(err => {
            console.error('[FilesPage] failed to erase files', err);
        });
    };

    if (isPending) return <Loading />;
    if (error) return <p>{getFileError(error)}</p>;
    if (!files.length) return <p>{globalize.translate('FilesNoneDeleted')}</p>;

    return (
        <>
            <p>
                {globalize.translate('FilesSpace', formatSize(files.reduce((sum, file) => sum + file.Bytes, 0)))}
                {!!data?.Drives.length && (
                    <span className='secondary'> · {globalize.translate('FilesWhere', data.Drives.join(', '))}</span>
                )}
            </p>
            <div className='fileActions'>
                <FormControlLabel
                    control={
                        <Checkbox
                            checked={!!selected.length && selected.length === available.length}
                            indeterminate={!!selected.length && selected.length < available.length}
                            onChange={onSelectAll}
                        />
                    }
                    label={selected.length ? globalize.translate('FilesSelected', selected.length) : globalize.translate('FilesSelectAll')}
                />
                {data?.CanPutBack && (
                    // eslint-disable-next-line react/jsx-no-bind
                    <Button variant='contained' disabled={!returnable.length} onClick={onPutBack}>{globalize.translate('FilesPutBack')}</Button>
                )}
                {data?.CanErase && (
                    // eslint-disable-next-line react/jsx-no-bind
                    <Button variant='outlined' color='error' disabled={!selected.length} onClick={onErase}>{globalize.translate('FilesErase')}</Button>
                )}
            </div>
            <div className='vertical-list'>
                {files.slice(0, count).map(file => (
                    <DeletedRow
                        key={file.Id}
                        file={file}
                        isSelected={selection.includes(file.Id) && file.IsAvailable}
                        onSelect={onSelect}
                        onPutBack={data?.CanPutBack ? putBack : undefined}
                    />
                ))}
            </div>
            {files.length > count && <Button onClick={onShowMore}>{globalize.translate('FilesShowMore')}</Button>}
        </>
    );
};

const KIND_ICONS: Record<FileOperationKind, string> = {
    Delete: 'delete',
    Erase: 'delete_forever',
    Move: 'drive_file_move',
    MoveUploads: 'cloud_done',
    NewFolder: 'create_new_folder',
    PutBack: 'restore_from_trash',
    Rename: 'drive_file_rename_outline',
    Undo: 'undo'
};

interface HistoryLinkProps {
    entry?: FileEntry
    text: string
    serverId: string
}

/** Opens a file or folder, if it is still in the library. */
const HistoryLink: FC<HistoryLinkProps> = ({ entry, text, serverId }) => {
    if (!entry?.ItemId) return <span>{text}</span>;

    const path = entry.IsFolder ? `/list?parentId=${entry.ItemId}` : `/details?id=${entry.ItemId}`;
    return <Link className='button-link' to={`${path}&serverId=${serverId}`}>{text}</Link>;
};

const HistoryEntry: FC<{ entry: FileEntry, isOnly: boolean, kind: FileOperationKind, serverId: string }> = ({ entry, isOnly, kind, serverId }) => {
    const name = entry.NewName ? globalize.translate('FilesFromTo', entry.Name, entry.NewName) : entry.Name;
    const place = entry.From && entry.To && entry.From !== entry.To && kind !== 'MoveUploads' ?
        globalize.translate('FilesFromTo', entry.From, entry.To) :
        entry.To || entry.From;

    return (
        <li>
            {isOnly ? entry.NewName && <div className='secondary'>{name}</div> : <HistoryLink entry={entry} text={name} serverId={serverId} />}
            <div className='secondary'>{place}</div>
            {entry.Error && <div className='fileError'>{entry.Error}</div>}
        </li>
    );
};

const HistoryRow: FC<{ operation: FileOperation, serverId: string }> = ({ operation, serverId }) => {
    const onUndo = useCallback(() => {
        undoOperation(serverId, operation.Id).catch(err => {
            console.error('[FilesPage] failed to undo', err);
        });
    }, [ operation.Id, serverId ]);
    const entries = operation.Entries.slice(0, MAX_ENTRIES);
    const isOnly = operation.Total === 1;

    return (
        <div className='listItem listItem-border fileRow'>
            <span className={`material-icons fileIcon ${KIND_ICONS[operation.Kind]}`} aria-hidden='true' />
            <div className='fileText'>
                <div className='fileName'>
                    <HistoryLink entry={isOnly ? entries[0] : undefined} text={describeOperation(operation)} serverId={serverId} />
                </div>
                <div className='secondary'>
                    {formatTime(operation.Time)} {globalize.translate('FilesBy', operation.User)}
                    {operation.IsUndone && ` · ${globalize.translate('FilesUndone')}`}
                </div>
                <ul className='fileEntries'>
                    {entries.map(entry => (
                        <HistoryEntry key={`${entry.From}/${entry.Name}/${entry.NewName}`} entry={entry} isOnly={isOnly} kind={operation.Kind} serverId={serverId} />
                    ))}
                    {operation.Total > entries.length && <li>{globalize.translate('FilesMore', operation.Total - entries.length)}</li>}
                </ul>
            </div>
            {operation.CanUndo && <Button className='btnUndo' variant='text' onClick={onUndo}>{globalize.translate('FilesUndo')}</Button>}
        </div>
    );
};

/** What was done with files. */
const HistoryList: FC = () => {
    const { user } = useApi();
    const { data, error, isPending } = useFiles<FileOperation[]>('History');

    if (isPending) return <Loading />;
    if (error) return <p>{getFileError(error)}</p>;
    if (!data?.length) return <p>{globalize.translate('FilesNoHistory')}</p>;

    return (
        <div className='vertical-list'>
            {data.map(operation => <HistoryRow key={operation.Id} operation={operation} serverId={user?.ServerId ?? ''} />)}
        </div>
    );
};

/** Lists deleted files, which can be put back, and everything that was done with files. */
const FilesPage: FC = () => {
    const { user } = useApi();
    const canSeeDeleted = useMemo(() => canSeeDeletedFiles(user), [ user ]);
    const [ chosenTab, setChosenTab ] = useState<string>();
    const tab = chosenTab ?? (canSeeDeleted ? 'deleted' : 'history');
    const onTabChange = useCallback((_e: SyntheticEvent, value: string) => setChosenTab(value), []);

    return (
        <Page
            id='filesPage'
            title={globalize.translate('FilesPage')}
            className='mainAnimatedPage libraryPage noSecondaryNavPage allLibraryPage'
            isMenuButtonEnabled
        >
            <div className='padded-left padded-right padded-bottom-page filesContent'>
                <Tabs value={tab} onChange={onTabChange}>
                    {canSeeDeleted && <Tab value='deleted' label={globalize.translate('FilesDeleted')} />}
                    <Tab value='history' label={globalize.translate('FilesHistory')} />
                </Tabs>
                {user && (tab === 'deleted' ? <DeletedList /> : <HistoryList />)}
            </div>
        </Page>
    );
};

export default FilesPage;
