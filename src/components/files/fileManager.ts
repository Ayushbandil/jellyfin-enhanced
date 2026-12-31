import escapeHtml from 'escape-html';

import alert from 'components/alert';
import dialogHelper from 'components/dialogHelper/dialogHelper';
import layoutManager from 'components/layoutManager';
import loading from 'components/loading/loading';
import { EventType } from 'constants/eventType';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import { history } from 'RootAppRouter';
import Events from 'utils/events';
import { getReadableSize } from 'utils/file';
import { queryClient } from 'utils/query/queryClient';

import { type FileCheck, type FileJob, type FileOperation, getFileError, requestFiles } from './fileApi';
import { formatEventName, getVisitNumber, isEventName, parseEventName, splitExtension } from './fileNames';

import 'elements/emby-button/emby-button';
import 'elements/emby-button/paper-icon-button-light';
import 'elements/emby-input/emby-input';
import 'material-design-icons-iconfont';
import 'components/formdialog.scss';
import './files.scss';

interface FileItem {
    Id: string
    Name: string
    ServerId: string
    IsFolder?: boolean
    Path?: string | null
    ParentId?: string
}

interface FolderItem extends FileItem {
    Type?: string
    CollectionType?: string
    CanOrganize?: boolean
}

type CloseDialog = (result?: unknown) => void;

const NOTICE_TIME = 10000;
const POLL_TIME = 700;

const t = (key: string, ...args: (string | number)[]) => escapeHtml(globalize.translate(key, ...args));

const formatSize = (bytes: number) => (bytes > 0 ? getReadableSize(bytes) : '0 Bytes');

const getFileName = (item: FileItem) => item.Path?.replace(/^.*[\\/]/, '') || item.Name;

const wait = (time: number) => new Promise(resolve => {
    setTimeout(resolve, time);
});

function formatCount(count: number) {
    return globalize.translate(count === 1 ? 'FilesCountOne' : 'FilesCount', count.toLocaleString(globalize.getCurrentDateTimeLocale()));
}

/** Reads everything again that can show files. */
export function refreshFiles() {
    document.querySelectorAll<HTMLElement & { notifyRefreshNeeded?: (isInForeground: boolean) => void }>('.itemsContainer').forEach(container => {
        container.notifyRefreshNeeded?.(true);
    });
    Events.trigger(document, EventType.REFRESH_NEEDED);
    void queryClient.invalidateQueries({ queryKey: [ 'Files' ] });
    void queryClient.invalidateQueries({ predicate: query => query.queryKey.includes('WaitingUploads') });
}

/** Opens a dialog. It resolves with what the dialog was closed with, or with nothing if the user went back. */
function openDialog<T>(title: string, content: string, init: (dialog: HTMLElement, close: CloseDialog) => void): Promise<T | undefined> {
    const dialog: HTMLElement = dialogHelper.createDialog({
        removeOnClose: true,
        scrollY: false,
        size: layoutManager.tv ? 'fullscreen' : undefined
    });
    dialog.classList.add('formDialog', 'filesDialog');
    dialog.innerHTML = `
        <div class="formDialogHeader">
            <button is="paper-icon-button-light" type="button" class="btnCancel autoSize" title="${t('ButtonBack')}"><span class="material-icons arrow_back" aria-hidden="true"></span></button>
            <h3 class="formDialogHeaderTitle">${escapeHtml(title)}</h3>
        </div>
        <div class="formDialogContent smoothScrollY">
            <form class="dialogContentInner dialog-content-centered filesForm">${content}</form>
        </div>`;

    let result: unknown;
    const close = (value?: unknown) => {
        result = value;
        dialogHelper.close(dialog);
    };
    dialog.querySelector('.btnCancel')?.addEventListener('click', () => close());
    init(dialog, close);

    return dialogHelper.open(dialog).then(() => result as T | undefined);
}

const getFooter = (text: string, className = 'button-submit') => (
    `<div class="formDialogFooter filesFooter"><button is="emby-button" type="submit" class="raised block formDialogFooterItem btnSubmit ${className}"><span>${escapeHtml(text)}</span></button></div>`
);

function onSubmit(dialog: HTMLElement, submit: () => void) {
    dialog.querySelector('form')?.addEventListener('submit', e => {
        e.preventDefault();
        e.stopPropagation();
        submit();
    });
}

let noticeTimeout: ReturnType<typeof setTimeout> | undefined;

function closeNotice() {
    clearTimeout(noticeTimeout);
    document.querySelector('.filesNotice')?.remove();
}

/** Shows a line at the bottom of the page, with an optional button. */
function showNotice(text: string, buttonText?: string, onClick?: () => void, isRemaining = false) {
    closeNotice();
    const notice = document.createElement('div');
    notice.className = 'filesNotice';
    notice.setAttribute('role', 'status');
    const label = document.createElement('span');
    label.className = 'filesNoticeText';
    label.textContent = text;
    notice.append(label);
    if (buttonText) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'filesNoticeButton';
        button.textContent = buttonText;
        button.addEventListener('click', () => {
            if (!isRemaining) closeNotice();
            onClick?.();
        });
        notice.append(button);
    }
    document.body.append(notice);
    if (!isRemaining) noticeTimeout = setTimeout(closeNotice, NOTICE_TIME);
    return label;
}

const DONE_TEXT: Record<FileOperation['Kind'], string> = {
    Delete: 'FilesDoneDelete',
    Erase: 'FilesDoneErase',
    Move: 'FilesDoneMove',
    MoveUploads: 'FilesDoneMoveUploads',
    NewFolder: 'FilesDoneNewFolder',
    PutBack: 'FilesDonePutBack',
    Rename: 'FilesDoneRename',
    Undo: 'FilesDoneUndo'
};

/** Describes what was done, such as "3 items moved". */
export function describeOperation(operation: FileOperation) {
    const [ entry ] = operation.Entries;
    if (operation.Total === 1 && entry) return globalize.translate(DONE_TEXT[operation.Kind], `“${entry.Name}”`);

    const items = globalize.translate(operation.Done === 1 ? 'FilesItemsOne' : 'FilesItems', operation.Done);
    return globalize.translate(DONE_TEXT[operation.Kind], items);
}

/** An item gets a new id with its new place. Goes on with it if the page shows that item. */
function followItem(oldId?: string | null, newId?: string | null) {
    if (!oldId || !newId || oldId === newId) return;

    const { pathname, search } = history.location;
    if (search.includes(oldId)) history.replace(pathname + search.split(oldId).join(newId));
}

async function showResult(serverId: string, operation: FileOperation) {
    if (operation.Done) {
        showNotice(
            describeOperation(operation),
            operation.CanUndo ? globalize.translate('FilesUndo') : undefined,
            () => {
                void undoOperation(serverId, operation.Id, operation.Entries);
            }
        );
    }

    const failed = operation.Entries.filter(entry => entry.Error);
    if (failed.length) {
        const lines = failed.slice(0, 8).map(entry => (entry.Name ? `${entry.Name}: ${entry.Error}` : entry.Error));
        if (operation.Total - operation.Done > lines.length) lines.push('…');
        await alert({
            title: operation.Done ? globalize.translate('FilesSomeFailed', operation.Total - operation.Done, operation.Total) : globalize.translate('FilesFailed'),
            text: lines.join('\n')
        });
    } else if (!operation.Total) {
        showNotice(globalize.translate('FilesNothingToDo'));
    }
}

/** Does something with files, shows how far it is, and offers to undo it. */
export async function runFileJob(serverId: string, path: string, data?: unknown): Promise<FileOperation | null> {
    loading.show();
    let result: FileOperation | null = null;
    try {
        let job = await requestFiles<FileJob>(serverId, 'POST', path, data);
        if (job.State !== 'Finished') {
            loading.hide();
            const { Id: id } = job;
            const getText = () => (
                job.State === 'Waiting' ? globalize.translate('FilesWaiting') : globalize.translate('FilesRunning', job.Percent)
            );
            const label = showNotice(getText(), globalize.translate('FilesStop'), () => {
                requestFiles(serverId, 'DELETE', `Jobs/${id}`).catch(err => {
                    console.error('[fileManager] failed to stop', err);
                });
            }, true);
            while (job.State !== 'Finished') {
                await wait(POLL_TIME);
                try {
                    job = await requestFiles<FileJob>(serverId, 'GET', `Jobs/${id}`);
                } catch (err) {
                    // The connection of a phone can drop for a moment
                    if ((err as { response?: unknown }).response) throw err;
                }
                label.textContent = getText();
            }
            closeNotice();
        }

        if (job.Error) throw new FileJobError(job.Error);
        result = job.Result ?? null;
    } catch (err) {
        console.error('[fileManager] failed', path, err);
        loading.hide();
        closeNotice();
        refreshFiles();
        await alert({ title: globalize.translate('FilesFailed'), text: err instanceof FileJobError ? err.message : getFileError(err) });
        return null;
    } finally {
        loading.hide();
    }

    refreshFiles();
    if (result) await showResult(serverId, result);
    return result;
}

class FileJobError extends Error {}

/** Undoes something that was done. */
export async function undoOperation(serverId: string, operationId: string, entries: FileOperation['Entries'] = []) {
    const result = await runFileJob(serverId, `History/${operationId}/Undo`);
    if (entries.length === 1 && result?.Done) followItem(entries[0].ItemId, result.Entries[0]?.ItemId);
    return result;
}

async function check(serverId: string, itemIds: string[], destinationId?: string) {
    loading.show();
    try {
        return await requestFiles<FileCheck>(serverId, 'POST', 'Check', { ItemIds: itemIds, DestinationId: destinationId });
    } catch (err) {
        loading.hide();
        await alert({ title: globalize.translate('FilesFailed'), text: getFileError(err) });
        return null;
    } finally {
        loading.hide();
    }
}

const getList = (texts: string[]) => texts.map(text => '<li>' + escapeHtml(text) + '</li>').join('');

function getProblems(problems: FileCheck['Problems']) {
    if (!problems.length) return '';

    const lines = problems.slice(0, 8).map(({ Name, Problem }) => (Name ? `${Name}: ${Problem}` : Problem));
    return `<div class="filesWarning"><p>${t('FilesProblems')}</p><ul>${getList(lines)}</ul></div>`;
}

const getConfirmInput = (label: string) => (
    `<div class="inputContainer"><input is="emby-input" type="text" class="txtConfirm" autocomplete="off" autocapitalize="off" spellcheck="false" label="${label}" /></div>`
);

/**
 * Deletes library files after a question. They go to Jellyfin Deleted and can come back.
 * @returns True if at least one was deleted.
 */
export async function deleteFiles(serverId: string, itemIds: string[], name?: string): Promise<boolean> {
    const info = await check(serverId, itemIds);
    if (!info) return false;

    const isNothingLeft = info.Problems.length >= itemIds.length;
    if (isNothingLeft) {
        await alert({ title: globalize.translate('FilesFailed'), text: info.Problems[0]?.Problem });
        return false;
    }

    const count = itemIds.length - info.Problems.length;
    const title = count === 1 && name ? globalize.translate('FilesDeleteTitle', name) : globalize.translate('FilesDeleteTitleMany', count);
    const { Confirm: confirmText } = info;
    const answer = await openDialog<string>(
        title,
        `<p class="filesFacts">${escapeHtml(formatCount(info.Files))} · ${escapeHtml(formatSize(info.Bytes))}</p>
        <p>${t('FilesDeleteHelp')}</p>
        ${getProblems(info.Problems)}
        ${confirmText ? getConfirmInput(t('FilesDeleteConfirm', confirmText)) : ''}
        ${getFooter(globalize.translate('Delete'), 'button-delete')}`,
        (dialog, close) => {
            const input = dialog.querySelector<HTMLInputElement>('.txtConfirm');
            const button = dialog.querySelector<HTMLButtonElement>('.btnSubmit')!;
            const isConfirmed = () => !confirmText || input?.value.trim().toLowerCase() === confirmText.toLowerCase();
            button.disabled = !isConfirmed();
            input?.addEventListener('input', () => {
                button.disabled = !isConfirmed();
            });
            onSubmit(dialog, () => {
                if (isConfirmed()) close(input?.value || 'yes');
            });
        }
    );
    if (!answer) return false;

    const result = await runFileJob(serverId, 'Delete', { ItemIds: itemIds, Confirm: confirmText ? answer : null });
    return !!result?.Done;
}

const getEventInputs = () => (
    `<div class="filesEvent">
        <div class="inputContainer"><input is="emby-input" type="text" class="txtDate" autocomplete="off" label="${t('FilesEventDate')}" /></div>
        <div class="inputContainer"><input is="emby-input" type="text" class="txtTitle" autocomplete="off" label="${t('FilesEventTitle')}" /></div>
        <div class="inputContainer"><input is="emby-input" type="number" min="1" class="txtVisit" label="${t('FilesEventVisit')}" /></div>
    </div>`
);

/**
 * Renames a file or folder.
 * @returns True if it has a new name.
 */
export async function renameFile(item: FileItem): Promise<boolean> {
    const oldName = getFileName(item);
    const [ stem, extension ] = item.IsFolder ? [ oldName, '' ] : splitExtension(oldName);
    const event = item.IsFolder ? parseEventName(stem) : null;
    const name = await openDialog<string>(
        globalize.translate('ButtonRename'),
        `${event ? getEventInputs() : ''}
        <div class="inputContainer"><input is="emby-input" type="text" class="txtName" autocomplete="off" spellcheck="false" label="${t('FilesName')}" /><div class="fieldDescription">${extension ? t('FilesExtensionStays', extension) : ''}</div></div>
        <p class="filesWarning filesEventWarning hide">${t('FilesEventLost')}</p>
        ${getFooter(globalize.translate('ButtonRename'))}`,
        (dialog, close) => {
            const get = (selector: string) => dialog.querySelector<HTMLInputElement>(selector)!;
            const txtName = get('.txtName');
            const button = dialog.querySelector<HTMLButtonElement>('.btnSubmit')!;
            const update = () => {
                const value = txtName.value.trim();
                button.disabled = !value || value === stem;
                dialog.querySelector('.filesEventWarning')?.classList.toggle('hide', !item.IsFolder || !isEventName(stem) || isEventName(value));
            };
            txtName.value = stem;
            txtName.addEventListener('input', update);
            if (event) {
                const [ txtDate, txtTitle, txtVisit ] = [ '.txtDate', '.txtTitle', '.txtVisit' ].map(get);
                txtDate.value = event.date;
                txtTitle.value = event.title;
                txtVisit.value = getVisitNumber(event.visit);
                const onEventInput = () => {
                    txtName.value = formatEventName(txtDate.value, txtTitle.value, txtVisit.value, event.visit);
                    update();
                };
                for (const input of [ txtDate, txtTitle, txtVisit ]) input.addEventListener('input', onEventInput);
            }
            update();
            dialog.addEventListener('opened', () => {
                const input = event ? get('.txtTitle') : txtName;
                input.focus();
                input.select();
            });
            onSubmit(dialog, () => {
                if (!button.disabled) close(txtName.value.trim());
            });
        }
    );
    if (!name) return false;

    const result = await runFileJob(item.ServerId, 'Rename', { ItemId: item.Id, Name: name + extension });
    if (result?.Done) followItem(item.Id, result.Entries[0]?.ItemId);
    return !!result?.Done;
}

/**
 * Makes a folder.
 * @returns What was done, or nothing.
 */
export async function createFolder(parent: FileItem): Promise<FileOperation | null> {
    const name = await openDialog<string>(
        globalize.translate('FilesNewFolder'),
        `<p class="secondary">${t('FilesNewFolderIn', parent.Name)}</p>
        <div class="inputContainer"><input is="emby-input" type="text" class="txtName" autocomplete="off" label="${t('FilesName')}" /><div class="fieldDescription">${t('FilesNewFolderHelp')}</div></div>
        ${getFooter(globalize.translate('Create'))}`,
        (dialog, close) => {
            const input = dialog.querySelector<HTMLInputElement>('.txtName')!;
            const button = dialog.querySelector<HTMLButtonElement>('.btnSubmit')!;
            button.disabled = true;
            input.addEventListener('input', () => {
                button.disabled = !input.value.trim();
            });
            dialog.addEventListener('opened', () => input.focus());
            onSubmit(dialog, () => {
                if (input.value.trim()) close(input.value.trim());
            });
        }
    );
    return name ? runFileJob(parent.ServerId, 'Folder', { ParentId: parent.Id, Name: name }) : null;
}

/** Lets the user pick a folder of a photo library. */
function pickFolder(serverId: string, itemIds: string[]): Promise<FolderItem | undefined> {
    const apiClient = ServerConnections.getApiClient(serverId)!;
    const userId = apiClient.getCurrentUserId();
    const getFolder = (id: string) => apiClient.getItem(userId, id) as Promise<FolderItem>;
    const title = globalize.translate(itemIds.length === 1 ? 'FilesMoveTitleOne' : 'FilesMoveTitle', itemIds.length);

    return openDialog<FolderItem>(
        title,
        `<div class="filesPath"></div>
        <div class="filesFolders"></div>
        <div class="formDialogFooter filesFooter">
            <button is="emby-button" type="button" class="raised formDialogFooterItem btnNewFolder"><span class="material-icons create_new_folder" aria-hidden="true"></span><span>${t('FilesNewFolder')}</span></button>
            <button is="emby-button" type="submit" class="raised formDialogFooterItem button-submit btnSubmit"><span>${t('FilesMoveHere')}</span></button>
        </div>`,
        (dialog, close) => {
            let path: FolderItem[] = [];
            let request = 0;
            const pathElement = dialog.querySelector('.filesPath')!;
            const list = dialog.querySelector('.filesFolders')!;
            const submit = dialog.querySelector<HTMLButtonElement>('.btnSubmit')!;
            const newFolder = dialog.querySelector<HTMLButtonElement>('.btnNewFolder')!;

            const createButton = (className: string, text: string, onClick: () => void, icon?: string) => {
                const button = document.createElement('button');
                button.type = 'button';
                button.className = className;
                if (icon) {
                    const image = document.createElement('span');
                    image.className = `material-icons ${icon}`;
                    image.setAttribute('aria-hidden', 'true');
                    button.append(image);
                }
                const label = document.createElement('span');
                label.textContent = text;
                button.append(label);
                button.addEventListener('click', onClick);
                return button;
            };

            const show = async (newPath: FolderItem[]) => {
                path = newPath;
                const current = path.at(-1);
                const id = ++request;
                submit.disabled = !current?.CanOrganize;
                newFolder.disabled = !current?.CanOrganize;
                const parts = newPath.map((folder, index) => createButton('filesPathPart', folder.Name, () => {
                    void show(newPath.slice(0, index + 1));
                }));
                pathElement.textContent = '';
                pathElement.append(createButton('filesPathPart', globalize.translate('HeaderLibraries'), () => {
                    void show([]);
                }), ...parts);
                list.textContent = '…';

                try {
                    const result = current ?
                        await apiClient.getItems(userId, { ParentId: current.Id, Filters: 'IsFolder', Fields: 'CanDelete,Path', SortBy: 'SortName', EnableImages: false, EnableUserData: false }) :
                        await apiClient.getUserViews({}, userId);
                    if (id !== request) return;

                    const folders = (result.Items as FolderItem[]).filter(folder => (
                        !itemIds.includes(folder.Id) && (current || [ 'homevideos', 'photos' ].includes(folder.CollectionType ?? ''))
                    ));
                    list.textContent = folders.length ? '' : globalize.translate('FilesNoFolders');
                    list.append(...folders.map(folder => (
                        createButton('filesFolder', folder.Name, () => {
                            void openFolder(folder);
                        }, current ? 'folder' : 'photo_library')
                    )));
                } catch (err) {
                    console.error('[fileManager] failed to list the folders', err);
                    if (id === request) list.textContent = globalize.translate('ErrorDefault');
                }
            };

            const openFolder = async (folder: FolderItem) => {
                // The list of libraries doesn't say what the user can do there
                const item = path.length ? folder : await getFolder(folder.Id);
                await show([ ...path, item ]);
            };

            // Starts in the folder where the files are
            const start = async () => {
                const ancestors = await apiClient.getAncestorItems(itemIds[0], userId) as FolderItem[];
                const library = ancestors.findIndex(({ Type }) => Type === 'CollectionFolder');
                const folders = await Promise.all(ancestors.slice(0, library + 1).map(({ Id }) => getFolder(Id)));
                folders.reverse();
                await show(folders);
            };

            newFolder.addEventListener('click', () => {
                const parent = path.at(-1);
                if (!parent) return;
                createFolder(parent).then(async result => {
                    const id = result?.Entries[0]?.ItemId;
                    if (id) await show([ ...path, await getFolder(id) ]);
                }).catch(err => {
                    console.error('[fileManager] failed to make a folder', err);
                });
            });
            onSubmit(dialog, () => {
                if (path.length && !submit.disabled) close(path.at(-1));
            });
            start().catch(err => {
                console.error('[fileManager] failed to open the folder', err);
                void show([]);
            });
        }
    );
}

function getConflicts(names: string[]) {
    if (!names.length) return '';

    const lines = names.slice(0, 5);
    if (names.length > lines.length) lines.push('…');
    return `<p>${t(names.length === 1 ? 'FilesConflictsOne' : 'FilesConflicts', names.length)}</p>
        <ul class="secondary">${getList(lines)}</ul>
        <label class="filesChoice"><input type="radio" name="conflict" value="both" checked /><span>${t('FilesKeepBoth')}</span></label>
        <label class="filesChoice"><input type="radio" name="conflict" value="skip" /><span>${t('FilesSkip')}</span></label>`;
}

/** Tells what a move changes, if there is anything to know. */
async function confirmMove(info: FileCheck, destination: FolderItem): Promise<{ skipExisting: boolean } | undefined> {
    const facts: string[] = [];
    if (info.Gains.length) facts.push(t('FilesMoveGains', info.Gains.join(', ')));
    if (info.Loses.length) facts.push(t('FilesMoveLoses', info.Loses.join(', ')));
    if (info.IsOtherDrive) facts.push(t('FilesMoveOtherDrive', formatSize(info.Bytes)));
    if (!facts.length && !info.Conflicts.length && !info.Problems.length) return { skipExisting: false };

    return openDialog(
        globalize.translate('FilesMoveTo', destination.Name),
        `${facts.map(fact => '<p>' + fact + '</p>').join('')}
        ${getConflicts(info.Conflicts)}
        ${getProblems(info.Problems)}
        ${getFooter(globalize.translate('FilesMove'))}`,
        (dialog, close) => {
            onSubmit(dialog, () => close({ skipExisting: !!dialog.querySelector('[value="skip"]:checked') }));
        }
    );
}

/**
 * Moves files and folders to another folder that the user picks.
 * @returns True if at least one was moved.
 */
export async function moveFiles(serverId: string, itemIds: string[]): Promise<boolean> {
    const destination = await pickFolder(serverId, itemIds);
    if (!destination) return false;

    const info = await check(serverId, itemIds, destination.Id);
    if (!info) return false;

    const choice = await confirmMove(info, destination);
    if (!choice) return false;

    const result = await runFileJob(serverId, 'Move', { ItemIds: itemIds, DestinationId: destination.Id, SkipExisting: choice.skipExisting });
    if (itemIds.length === 1 && result?.Done) followItem(itemIds[0], result.Entries[0]?.ItemId);
    return !!result?.Done;
}

/** Asks for the password before deleted files are erased for good. */
export async function eraseFiles(serverId: string, ids: string[], files: number, bytes: number): Promise<boolean> {
    const password = await openDialog<{ value: string }>(
        globalize.translate('FilesErase'),
        `<p class="filesFacts">${escapeHtml(formatCount(files))} · ${escapeHtml(formatSize(bytes))}</p>
        <p class="filesWarning">${t('FilesEraseHelp')}</p>
        <div class="inputContainer"><input is="emby-input" type="password" class="txtPassword" autocomplete="current-password" label="${t('FilesErasePassword')}" /></div>
        ${getFooter(globalize.translate('FilesErase'), 'button-delete')}`,
        (dialog, close) => {
            const input = dialog.querySelector<HTMLInputElement>('.txtPassword')!;
            dialog.addEventListener('opened', () => input.focus());
            onSubmit(dialog, () => close({ value: input.value }));
        }
    );
    if (!password) return false;

    const result = await runFileJob(serverId, 'Deleted/Erase', { Ids: ids, Password: password.value });
    return !!result?.Done;
}
