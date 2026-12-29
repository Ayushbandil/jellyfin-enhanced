import escapeHtml from 'escape-html';

import confirm from 'components/confirm/confirm';
import toast from 'components/toast/toast';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import shell from 'scripts/shell';
import Events from 'utils/events';
import { getReadableSize } from 'utils/file';

import './uploads.scss';

/** Files that are sent at the same time. */
const PARALLEL_UPLOADS = 2;

/** Rows in the panel, so that thousands of files do not slow down the page. */
const MAX_ROWS = 100;

/** Time between listing finished files during a long batch. */
const SHOW_INTERVAL = 60 * 1000;

const PROGRESS_INTERVAL = 250;
const MAX_RETRY_DELAY = 30 * 1000;
const MAX_RETRIES = 20;

/** A piece that gets no further for this long is sent again. */
const STALL_TIMEOUT = 90 * 1000;

/** The server checks the whole file after the last piece. */
const ANSWER_TIMEOUT = 5 * 60 * 1000;

/** Files that systems create in folders on their own. */
const SYSTEM_FILES = [ 'thumbs.db', 'desktop.ini', 'icon\r' ];

const MIME_TYPES = new Map([
    [ '.jpg', 'image/jpeg' ],
    [ '.png', 'image/png' ],
    [ '.gif', 'image/gif' ],
    [ '.webp', 'image/webp' ],
    [ '.heic', 'image/heic' ],
    [ '.mp4', 'video/mp4' ],
    [ '.mov', 'video/quicktime' ],
    [ '.mkv', 'video/x-matroska' ],
    [ '.avi', 'video/x-msvideo' ],
    [ '.webm', 'video/webm' ],
    [ '.3gp', 'video/3gpp' ]
]);

const Status = {
    Waiting: 'waiting',
    Uploading: 'uploading',
    Done: 'done',
    Skipped: 'skipped',
    Failed: 'failed'
};

/** The messages of the errors that the server reports. */
const ERROR_TEXT = {
    BadName: 'UploadErrorBadName',
    Content: 'UploadErrorContent',
    DiskFull: 'UploadErrorDiskFull',
    Duplicate: 'UploadErrorDuplicate',
    Empty: 'UploadErrorEmpty',
    NoDrive: 'UploadErrorNoDrive',
    NoFolder: 'UploadErrorNoFolder',
    NotAllowed: 'UploadErrorNotAllowed',
    OverLimit: 'UploadErrorOverLimit',
    TooLarge: 'UploadErrorTooLarge',
    TooMany: 'UploadErrorTooMany',
    Type: 'UploadErrorType',
    Unavailable: 'UploadErrorUnavailable'
};

/** Trying again does not help with these. */
const PERMANENT_ERRORS = [ 'BadName', 'Content', 'Empty', 'NoFolder', 'NotAllowed', 'TooLarge', 'TooMuch', 'Type' ];

class UploadError extends Error {
    constructor(status, code) {
        super(`Upload failed with status ${status} ${code || ''}`);
        this.status = status;
        this.code = code;
    }

    /** The connection, a proxy or the server had a problem that can go away. */
    get isTemporary() {
        return !this.code && (this.status === 0 || this.status === 408 || this.status === 429 || this.status >= 500)
            || this.code === 'Busy' || this.code === 'Offset';
    }
}

/**
 * Sends a request to the uploads API.
 * @param {string} serverId The server.
 * @param {string} method The method.
 * @param {string} path The path after /Uploads.
 * @param {object} [options]
 * @param {object} [options.json] The body, sent as JSON.
 * @param {Blob} [options.data] The body, sent as is.
 * @param {function} [options.onProgress] Gets the number of sent bytes.
 * @param {function} [options.onRequest] Gets the request, so that it can be aborted.
 * @returns {Promise<object>} The answer.
 */
function request(serverId, method, path, { json, data, onProgress, onRequest } = {}) {
    return new Promise((resolve, reject) => {
        const api = ServerConnections.getApi(serverId);
        if (!api?.accessToken) {
            reject(new UploadError(401));
            return;
        }

        const xhr = new XMLHttpRequest();
        let stallTimer;
        const restartStallTimer = timeout => {
            clearTimeout(stallTimer);
            stallTimer = setTimeout(() => xhr.abort(), timeout);
        };

        xhr.open(method, api.getUri(`/Uploads${path}`));
        xhr.setRequestHeader('Authorization', api.authorizationHeader);
        xhr.setRequestHeader('Accept', 'application/json');
        xhr.onload = () => {
            let answer = null;
            try {
                answer = JSON.parse(xhr.responseText);
            } catch {
                // Empty, or a page from a proxy
            }

            if (xhr.status >= 200 && xhr.status < 300) {
                resolve(answer);
            } else {
                reject(new UploadError(xhr.status, answer?.Code));
            }
        };
        xhr.onerror = () => reject(new UploadError(0));
        xhr.onabort = () => reject(new UploadError(0));
        xhr.onloadend = () => clearTimeout(stallTimer);
        onRequest?.(xhr);

        if (data) {
            xhr.setRequestHeader('Content-Type', 'application/octet-stream');
            xhr.upload.onprogress = e => {
                restartStallTimer(STALL_TIMEOUT);
                onProgress?.(e.loaded);
            };
            xhr.upload.onload = () => restartStallTimer(ANSWER_TIMEOUT);
            restartStallTimer(STALL_TIMEOUT);
            xhr.send(data);
        } else if (json) {
            xhr.setRequestHeader('Content-Type', 'application/json');
            xhr.send(JSON.stringify(json));
        } else {
            xhr.send();
        }
    });
}

function getExtension(name) {
    return name.slice(name.lastIndexOf('.')).toLowerCase();
}

function isSystemFile(path) {
    const parts = path.split('/');
    return parts.some(part => part.startsWith('.')) || SYSTEM_FILES.includes(parts[parts.length - 1].toLowerCase());
}

function getErrorText(entry) {
    const key = ERROR_TEXT[entry.error];
    if (!key) return globalize.translate(entry.error === 'SignedOut' ? 'UploadErrorSignedOut' : 'UploadErrorConnection');
    return globalize.translate(key, getExtension(entry.name).slice(1).toUpperCase());
}

function canRetry(entry) {
    return entry.status === Status.Failed && !PERMANENT_ERRORS.includes(entry.error);
}

/** The Android app gives the page at most one of the files that were chosen. */
function isLimitedToOneFile() {
    return !!window.NativeInterface && !!window.NativeShell?.openUrl;
}

async function showMenu(items, positionTo) {
    const { default: actionSheet } = await import('components/actionSheet/actionSheet');
    try {
        return await actionSheet.show({ items, positionTo });
    } catch {
        return null; // Closed
    }
}

/** Reads the files of dropped folders. */
async function readEntry(entry, prefix, files) {
    if (entry.isFile) {
        const file = await new Promise((resolve, reject) => {
            entry.file(resolve, reject);
        });
        files.push({ file, name: prefix + file.name });
        return;
    }

    const reader = entry.createReader();
    let children;
    do {
        // Browsers return at most 100 at a time
        children = await new Promise((resolve, reject) => {
            reader.readEntries(resolve, reject);
        });
        for (const child of children) {
            await readEntry(child, `${prefix}${entry.name}/`, files);
        }
    } while (children.length);
}

class UploadManager {
    entries = [];
    folders = new Map();
    isPaused = false;
    isCollapsed = false;
    target = null;
    dragDepth = 0;
    renderTimer = null;

    /**
     * Gets what the current user can upload into a folder.
     * @param {object} [item] The folder.
     * @param {object} [user] The current user.
     * @returns {Promise<object|null>} The limits, or null if uploads are not possible.
     */
    async getFolderInfo(item, user) {
        if (!item?.IsFolder || !user?.Policy?.EnableContentUploading) return null;

        try {
            const info = await request(item.ServerId, 'GET', `/Folder/${item.Id}`);
            return info?.CanUpload ? info : null;
        } catch (err) {
            console.debug('[uploads] uploads are not available', err);
            return null;
        }
    }

    /**
     * Sets the folder that gets the files that are dropped on the page.
     * @param {object|null} item The folder.
     * @param {object} [info] The limits.
     */
    setDropTarget(item, info) {
        this.target = item && info ? { item, info } : null;
        this.hideDropArea();

        if (this.target && !this.isListening) {
            this.isListening = true;
            document.addEventListener('dragenter', this.onDragEnter);
            document.addEventListener('dragover', this.onDragOver);
            document.addEventListener('dragleave', this.onDragLeave);
            document.addEventListener('drop', this.onDrop);
        }
    }

    /** Removes the drop target, if it is still this folder. */
    clearDropTarget(item) {
        if (this.target?.item.Id === item?.Id) this.setDropTarget(null);
    }

    hasDraggedFiles(e) {
        return !!this.target && Array.from(e.dataTransfer?.types || []).includes('Files');
    }

    onDragEnter = e => {
        if (!this.hasDraggedFiles(e)) return;
        e.preventDefault();
        this.dragDepth++;

        if (!this.dropArea) {
            this.dropArea = document.createElement('div');
            this.dropArea.className = 'uploadDropArea';
            this.dropArea.innerHTML = `<div class="uploadDropAreaText"><span class="material-icons cloud_upload" aria-hidden="true"></span><bdi>${escapeHtml(globalize.translate('UploadDropHere', this.target.item.Name))}</bdi></div>`;
            document.body.appendChild(this.dropArea);
        }
    };

    onDragOver = e => {
        if (!this.hasDraggedFiles(e)) return;
        e.preventDefault();
        e.dataTransfer.dropEffect = 'copy';
    };

    onDragLeave = e => {
        if (!this.hasDraggedFiles(e)) return;
        this.dragDepth--;
        if (this.dragDepth <= 0) this.hideDropArea();
    };

    onDrop = async e => {
        if (!this.hasDraggedFiles(e)) return;
        e.preventDefault();
        this.hideDropArea();

        const { item, info } = this.target;
        // The list of items is only available during the event
        const dropped = Array.from(e.dataTransfer.items || []).map(i => i.webkitGetAsEntry?.()).filter(Boolean);
        const plainFiles = Array.from(e.dataTransfer.files);
        const files = [];

        try {
            if (dropped.length) {
                for (const entry of dropped) {
                    await readEntry(entry, '', files);
                }
            } else {
                files.push(...plainFiles.map(file => ({ file, name: file.name })));
            }
        } catch (err) {
            console.error('[uploads] failed to read the dropped files', err);
            toast(globalize.translate('UploadErrorReading'));
        }

        this.add(item, info, files);
    };

    hideDropArea() {
        this.dragDepth = 0;
        this.dropArea?.remove();
        this.dropArea = null;
    }

    /**
     * Asks for files or a folder and uploads them.
     * @param {object} item The library folder.
     * @param {object} info The limits.
     * @param {HTMLElement} [positionTo] The button.
     */
    async pick(item, info, positionTo) {
        const input = document.createElement('input');
        input.type = 'file';
        input.multiple = true;

        if (isLimitedToOneFile()) {
            const choice = await showMenu([
                { name: globalize.translate('UploadInBrowser'), id: 'browser', icon: 'open_in_new' },
                { name: globalize.translate('UploadOneFile'), id: 'file', icon: 'insert_drive_file' }
            ], positionTo);
            if (choice === 'browser') shell.openUrl(window.location.href);
            if (choice !== 'file') return;
            input.multiple = false;
        }

        // Phones have no useful folder picker
        const canPickFolder = input.multiple && 'webkitdirectory' in input && !window.matchMedia('(pointer: coarse)').matches;
        if (canPickFolder) {
            const choice = await showMenu([
                { name: globalize.translate('UploadFiles'), id: 'files', icon: 'insert_drive_file' },
                { name: globalize.translate('UploadFolder'), id: 'folder', icon: 'folder' }
            ], positionTo);
            if (!choice) return;
            input.webkitdirectory = choice === 'folder';
        }

        if (!input.webkitdirectory) {
            input.accept = [ ...new Set(info.Extensions.flatMap(e => (MIME_TYPES.has(e) ? [ MIME_TYPES.get(e), e ] : [ e ]))) ].join(',');
        }

        input.addEventListener('change', () => {
            this.add(item, info, Array.from(input.files).map(file => ({ file, name: file.webkitRelativePath || file.name })));
            input.remove();
        });
        // Some browsers drop the event when the input is not in the page
        input.className = 'hide';
        document.body.appendChild(input);
        this.input?.remove();
        this.input = input;
        input.click();
    }

    /** Adds files to the queue. */
    add(item, info, files) {
        // A finished list makes room for the new one
        if (!this.hasWork() && !this.entries.some(e => e.status === Status.Failed)) this.entries = [];

        const userId = ServerConnections.getApiClient(item.ServerId).getCurrentUserId();
        for (const { file, name: originalName } of files) {
            // Macs split accented letters into two characters
            const name = originalName.normalize('NFC');
            if (isSystemFile(name)) continue;

            if (this.entries.some(e => e.folderId === item.Id && e.name === name
                && (e.status === Status.Waiting || e.status === Status.Uploading))) {
                continue;
            }

            const entry = { file, name, folderId: item.Id, serverId: item.ServerId, userId, size: file.size, sent: 0, status: Status.Waiting };
            let error;
            if (!info.Extensions.includes(getExtension(name))) {
                error = 'Type';
            } else if (!file.size) {
                error = 'Empty';
            } else if (file.size > info.MaxFileBytes) {
                error = 'TooLarge';
            }

            if (error) {
                entry.status = Status.Skipped;
                entry.error = error;
            }
            this.entries.push(entry);
        }

        if (!this.entries.length) {
            toast(globalize.translate('UploadNothing'));
            return;
        }

        this.folders.set(item.Id, { item, info, hasNew: false, lastShown: Date.now() });
        this.isPaused = false;
        this.isCollapsed = false;
        window.addEventListener('beforeunload', this.onBeforeUnload);
        this.render();
        this.run();
    }

    hasWork() {
        return this.entries.some(e => e.status === Status.Waiting || e.status === Status.Uploading);
    }

    onBeforeUnload = e => {
        if (this.hasWork()) e.preventDefault();
    };

    run() {
        if (this.isPaused) return;

        const active = this.entries.filter(e => e.status === Status.Uploading).length;
        const next = this.entries.filter(e => e.status === Status.Waiting).slice(0, Math.max(0, PARALLEL_UPLOADS - active));
        for (const entry of next) {
            entry.status = Status.Uploading;
            this.upload(entry).catch(err => {
                console.error('[uploads] failed', err);
                entry.status = Status.Failed;
            }).then(() => {
                entry.xhr = null;
                this.scheduleRender();
                this.run();
                return this.showFinished(entry.folderId);
            }).catch(err => {
                console.error('[uploads] failed to show the finished files', err);
            });
        }

        this.updateWakeLock();
        this.scheduleRender();
    }

    /** Keeps the screen on, because phones stop uploads when it turns off. */
    updateWakeLock() {
        // One at a time, or a lock that arrives after a short upload would never be released
        this.wakeLockUpdate = (this.wakeLockUpdate || Promise.resolve()).then(async () => {
            const isNeeded = !this.isPaused && this.hasWork();
            if (isNeeded && (!this.wakeLock || this.wakeLock.released) && document.visibilityState === 'visible') {
                this.wakeLock = await navigator.wakeLock?.request('screen');
            } else if (!isNeeded && this.wakeLock) {
                const wakeLock = this.wakeLock;
                this.wakeLock = null;
                await wakeLock.release();
            }
        }).catch(err => {
            console.debug('[uploads] the screen can turn off', err);
        });
    }

    /** Continues right away when the connection or the page is back. */
    resume() {
        let hasFailed = false;
        for (const entry of this.entries) {
            if (entry.isRetrying) {
                entry.wake?.();
            } else if (entry.status === Status.Failed && !entry.error) {
                entry.status = Status.Waiting;
                hasFailed = true;
            }
        }

        if (hasFailed) this.run();
        this.updateWakeLock();
    }

    async upload(entry) {
        let retries = 0;
        entry.isStopped = false;

        while (!entry.isStopped) {
            try {
                if (ServerConnections.getApiClient(entry.serverId).getCurrentUserId() !== entry.userId) throw new UploadError(401);
                await this.send(entry, () => {
                    retries = 0;
                });
                return;
            } catch (err) {
                if (entry.isStopped) return;

                if (err.status === 401 || !(err instanceof UploadError)) {
                    entry.status = Status.Failed;
                    entry.error = err.status === 401 ? 'SignedOut' : 'Reading';
                    if (!(err instanceof UploadError)) console.error('[uploads] failed to send', entry.name, err);
                    return;
                }

                if (err.code === 'Duplicate') {
                    if (entry.id) {
                        // It arrived, only the answer was lost
                        this.setDone(entry);
                        return;
                    }

                    entry.status = Status.Skipped;
                    entry.error = err.code;
                    return;
                }

                // The upload was removed on the server, so start it again
                const isGone = err.code === 'Unknown';
                if (!err.isTemporary && !isGone || retries >= MAX_RETRIES) {
                    entry.status = Status.Failed;
                    entry.error = err.code;
                    return;
                }

                const delay = Math.min(1000 * 2 ** retries, MAX_RETRY_DELAY);
                retries++;
                entry.isRetrying = true;
                this.scheduleRender();
                await new Promise(resolve => {
                    entry.wake = resolve;
                    setTimeout(resolve, delay);
                });
                entry.isRetrying = false;
            }
        }
    }

    async send(entry, onPiece) {
        const onRequest = xhr => {
            entry.xhr = xhr;
        };

        // This returns the unfinished upload if the server already has a part of the file
        let state = await request(entry.serverId, 'POST', '', {
            json: { FolderId: entry.folderId, Name: entry.name, Size: entry.size, LastModified: entry.file.lastModified },
            onRequest
        });
        const { info } = this.folders.get(entry.folderId);
        entry.id = state.Id;

        while (!state.StoredName) {
            if (entry.isStopped) return;

            const offset = state.Offset;
            entry.sent = offset;
            this.scheduleRender();
            state = await request(entry.serverId, 'PATCH', `/${entry.id}?offset=${offset}`, {
                data: entry.file.slice(offset, offset + info.ChunkBytes),
                onProgress: sent => {
                    entry.sent = Math.min(offset + sent, entry.size);
                    this.scheduleRender();
                },
                onRequest
            });
            onPiece();
        }

        this.setDone(entry);
    }

    setDone(entry) {
        entry.sent = entry.size;
        entry.status = Status.Done;
        this.folders.get(entry.folderId).hasNew = true;
    }

    /** Lists the finished files of a folder when its batch ends, and now and then before that. */
    async showFinished(folderId) {
        const folder = this.folders.get(folderId);
        const isWorking = this.entries.some(e => e.folderId === folderId
            && (e.status === Status.Uploading || e.status === Status.Waiting && !this.isPaused));
        if (!folder?.hasNew || isWorking && Date.now() - folder.lastShown < SHOW_INTERVAL) return;

        folder.hasNew = false;
        folder.lastShown = Date.now();
        await request(folder.item.ServerId, 'POST', `/Folder/${folderId}/Show`);
        Events.trigger(this, 'uploadsshown', [ folderId ]);

        const info = await request(folder.item.ServerId, 'GET', `/Folder/${folderId}`);
        if (info?.CanUpload) {
            folder.info = info;
            this.scheduleRender();
        }
    }

    stop(entry) {
        entry.isStopped = true;
        entry.xhr?.abort();
        entry.wake?.();
    }

    togglePause() {
        this.isPaused = !this.isPaused;
        if (this.isPaused) {
            for (const entry of this.entries) {
                if (entry.status === Status.Uploading) {
                    // The copy keeps the queue independent of the request that is being stopped
                    this.stop(entry);
                    this.entries[this.entries.indexOf(entry)] = { ...entry, status: Status.Waiting, xhr: null, wake: null, isRetrying: false };
                }
            }
            this.updateWakeLock();
        }
        this.render();
        this.run();
    }

    /** Stops an upload and removes the part that the server has. */
    cancel(entry) {
        this.stop(entry);
        this.entries = this.entries.filter(e => e !== entry);
        if (entry.id && entry.status !== Status.Done) this.discard(entry);
        this.render();
        this.run();
    }

    async discard(entry, retries = 5) {
        try {
            await request(entry.serverId, 'DELETE', `/${entry.id}`);
        } catch (err) {
            // The server may still be reading the piece that was stopped
            if (err.isTemporary && retries) {
                setTimeout(() => this.discard(entry, retries - 1), 2000);
            }
        }
    }

    retry() {
        for (const entry of this.entries) {
            if (canRetry(entry)) {
                entry.status = Status.Waiting;
                entry.error = null;
            }
        }
        this.isPaused = false;
        this.render();
        this.run();
    }

    async close() {
        if (this.hasWork()) {
            try {
                await confirm({
                    title: globalize.translate('UploadCancelAll'),
                    text: globalize.translate('UploadCancelAllConfirm'),
                    confirmText: globalize.translate('UploadCancelAll'),
                    cancelText: globalize.translate('UploadContinue'),
                    primary: 'delete'
                });
            } catch {
                return; // Continue the uploads
            }
        }

        const unfinished = this.entries.filter(e => e.status !== Status.Done && e.status !== Status.Skipped);
        this.entries = [];
        for (const entry of unfinished) {
            this.stop(entry);
            if (entry.id) this.discard(entry);
        }
        window.removeEventListener('beforeunload', this.onBeforeUnload);
        this.updateWakeLock();
        this.render();
    }

    scheduleRender() {
        this.renderTimer ??= setTimeout(() => this.render(), PROGRESS_INTERVAL);
    }

    getTitle(counts, isWorking) {
        if (isWorking) {
            const total = this.entries.length - counts.skipped;
            return globalize.translate(this.isPaused ? 'UploadPaused' : 'UploadProgress', counts.done, total);
        }

        return globalize.translate(counts.failed ? 'UploadFinishedWithErrors' : 'UploadFinished', counts.done, counts.failed);
    }

    getRowHtml(entry, index) {
        const icon = {
            [Status.Done]: 'check_circle',
            [Status.Skipped]: 'remove_circle_outline',
            [Status.Failed]: 'error'
        }[entry.status];
        const percent = entry.size ? Math.floor(100 * entry.sent / entry.size) : 0;

        let text = getReadableSize(entry.size) || '';
        if (entry.error || entry.status === Status.Failed) {
            text = getErrorText(entry);
        } else if (entry.isRetrying) {
            text = globalize.translate('UploadRetrying');
        } else if (entry.status === Status.Uploading) {
            text = entry.sent >= entry.size ? globalize.translate('UploadChecking') : `${percent}%`;
        }

        const canCancel = entry.status === Status.Waiting || entry.status === Status.Uploading || entry.status === Status.Failed;
        const cancelText = escapeHtml(globalize.translate('ButtonCancel'));
        return `<div class="uploadRow uploadRow-${entry.status}">
            <div class="uploadRowText"><bdi class="uploadRowName" title="${escapeHtml(entry.name)}">${escapeHtml(entry.name)}</bdi><div class="uploadRowInfo">${escapeHtml(text)}</div></div>
            ${icon ? `<span class="material-icons ${icon}" aria-hidden="true"></span>` : ''}
            ${canCancel ? `<button type="button" class="uploadButton btnCancelUpload" data-index="${index}" title="${cancelText}" aria-label="${cancelText}: ${escapeHtml(entry.name)}"><span class="material-icons close" aria-hidden="true"></span></button>` : ''}
            ${entry.status === Status.Uploading ? `<div class="uploadBar"><div style="width:${percent}%"></div></div>` : ''}
        </div>`;
    }

    getFooterHtml(counts, isWorking) {
        const [ folder ] = Array.from(this.folders.values()).slice(-1);
        const lines = [];
        if (counts.skipped) lines.push(globalize.translate('UploadSkipped', counts.skipped));
        if (!isWorking && this.entries.some(canRetry)) lines.push(globalize.translate('UploadResumeHelp'));
        if (isWorking) lines.push(globalize.translate('UploadKeepOpen'));
        if (folder?.info.LimitBytes) {
            lines.push(globalize.translate('UploadUsed', getReadableSize(folder.info.UsedBytes) || '0 Bytes', getReadableSize(folder.info.LimitBytes)));
        }

        return '<div class="uploadFooter">' + lines.map(line => `<div>${escapeHtml(line)}</div>`).join('') + '</div>';
    }

    render() {
        clearTimeout(this.renderTimer);
        this.renderTimer = null;

        if (!this.entries.length) {
            this.panel?.remove();
            this.panel = null;
            return;
        }

        if (!this.panel) {
            this.panel = document.createElement('div');
            this.panel.className = 'uploadPanel';
            this.panel.setAttribute('role', 'region');
            this.panel.setAttribute('aria-label', globalize.translate('Upload'));
            this.panel.addEventListener('click', e => this.onPanelClick(e));
            document.body.appendChild(this.panel);
        }

        const counts = { done: 0, skipped: 0, failed: 0 };
        let total = 0;
        let sent = 0;
        for (const entry of this.entries) {
            if (entry.status in counts) counts[entry.status]++;
            if (entry.status !== Status.Skipped) {
                total += entry.size;
                sent += entry.sent;
            }
        }

        const isWorking = this.hasWork();
        const order = [ Status.Uploading, Status.Failed, Status.Skipped, Status.Waiting, Status.Done ];
        const rows = this.entries.map((entry, index) => ({ entry, index }))
            .sort((a, b) => order.indexOf(a.entry.status) - order.indexOf(b.entry.status));
        const button = (cssClass, icon, title) => `<button type="button" class="uploadButton ${cssClass}" title="${escapeHtml(globalize.translate(title))}" aria-label="${escapeHtml(globalize.translate(title))}"><span class="material-icons ${icon}" aria-hidden="true"></span></button>`;

        let pauseButton = '';
        if (isWorking) {
            pauseButton = this.isPaused ? button('btnPauseUploads', 'play_arrow', 'UploadContinue') : button('btnPauseUploads', 'pause', 'ButtonPause');
        } else if (this.entries.some(canRetry)) {
            pauseButton = button('btnRetryUploads', 'refresh', 'UploadRetry');
        }

        const oldList = this.panel.querySelector('.uploadList');
        const scrollTop = oldList?.scrollTop || 0;
        const focusedClass = this.panel.contains(document.activeElement) ? document.activeElement.classList[1] : null;
        const collapseButton = this.isCollapsed ? button('btnCollapseUploads', 'expand_less', 'ShowMore') : button('btnCollapseUploads', 'expand_more', 'ShowLess');
        const percent = total ? 100 * sent / total : 0;
        let html = `<div class="uploadHeader">
                <div class="uploadTitle" role="status">${escapeHtml(this.getTitle(counts, isWorking))}</div>
                ${pauseButton}${collapseButton}${button('btnCloseUploads', 'close', isWorking ? 'UploadCancelAll' : 'ButtonClose')}
            </div>`;

        if (isWorking) {
            html += `<div class="uploadBar uploadBar-total"><div style="width:${percent}%"></div></div>`;
        }

        if (!this.isCollapsed) {
            html += '<div class="uploadList">' + rows.slice(0, MAX_ROWS).map(({ entry, index }) => this.getRowHtml(entry, index)).join('');
            if (rows.length > MAX_ROWS) {
                html += `<div class="uploadMore">${escapeHtml(globalize.translate('UploadMoreFiles', rows.length - MAX_ROWS))}</div>`;
            }
            html += '</div>' + this.getFooterHtml(counts, isWorking);
        }

        this.panel.innerHTML = html;
        const list = this.panel.querySelector('.uploadList');
        if (list) list.scrollTop = scrollTop;
        if (focusedClass && focusedClass !== 'btnCancelUpload') this.panel.querySelector(`.${focusedClass}`)?.focus();
    }

    onPanelClick(e) {
        const button = e.target.closest('button');
        if (!button) return;

        if (button.classList.contains('btnPauseUploads')) {
            this.togglePause();
        } else if (button.classList.contains('btnRetryUploads')) {
            this.retry();
        } else if (button.classList.contains('btnCollapseUploads')) {
            this.isCollapsed = !this.isCollapsed;
            this.render();
        } else if (button.classList.contains('btnCloseUploads')) {
            this.close();
        } else if (button.classList.contains('btnCancelUpload')) {
            const entry = this.entries[Number(button.dataset.index)];
            if (entry) this.cancel(entry);
        }
    }
}

export const uploadManager = new UploadManager();

document.addEventListener('visibilitychange', () => {
    if (document.visibilityState === 'visible') uploadManager.resume();
});
window.addEventListener('online', () => uploadManager.resume());
