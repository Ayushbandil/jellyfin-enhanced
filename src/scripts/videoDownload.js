import actionSheet from 'components/actionSheet/actionSheet';
import alert from 'components/alert';
import dialogHelper from 'components/dialogHelper/dialogHelper';
import loading from 'components/loading/loading';
import toast from 'components/toast/toast';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import { getReadableSize } from 'utils/file';

import 'elements/emby-button/emby-button';
import './videoDownload.scss';

const ORIGINAL = 'original';
const POLL_INTERVAL = 1000;
/** Lost connections are normal on phones. The server goes on in the meantime. */
const MAX_LOST_POLLS = 60;
/** A page in the background doesn't play the closing animation, so the end of it never comes. */
const MAX_CLOSE_TIME = 1000;

/**
 * Names a picture size the way cameras and players do.
 * @param {object} option A size from the server.
 * @returns {string} Such as '4K 60', '1080p 30' or '2.7K 240'.
 */
export function getSizeName({ Width, Height, FrameRate }) {
    const side = Math.max(Width, Height);
    let name;
    if (side >= 3800 && side <= 4100) {
        name = '4K';
    } else if (side > 2600) {
        name = `${Math.floor(side / 100) / 10}K`;
    } else {
        name = `${Math.min(Width, Height)}p`;
    }

    return FrameRate ? `${name} ${FrameRate}` : name;
}

/**
 * Gets the text for the time that is left.
 * @param {number} progress The progress in percent.
 * @param {number} elapsed The milliseconds since the start.
 * @returns {string} The text, empty while it is too early to tell.
 */
export function getTimeLeft(progress, elapsed) {
    if (progress < 3 || elapsed < 2000) return '';

    const seconds = elapsed / 1000 * (100 - progress) / progress;
    if (seconds < 60) return globalize.translate('DownloadSecondsLeft', Math.max(5, Math.ceil(seconds / 5) * 5));

    const minutes = Math.ceil(seconds / 60);
    return globalize.translate(minutes === 1 ? 'DownloadMinuteLeft' : 'DownloadMinutesLeft', minutes);
}

function getUrl(apiClient, itemId, path, params) {
    return apiClient.getUrl(`Items/${itemId}/Download/${path}`, params);
}

async function getOptions(apiClient, itemId) {
    loading.show();
    try {
        return await apiClient.getJSON(getUrl(apiClient, itemId, 'Options'));
    } catch (err) {
        console.error('[videoDownload] failed to get the sizes', err);
        return []; // The original can still be downloaded
    } finally {
        loading.hide();
    }
}

/** Files of a drive that is not connected are still in the library. */
async function isMissing(apiClient, itemId) {
    try {
        const info = await apiClient.ajax({
            type: 'POST',
            url: apiClient.getUrl('Items/Download/Zip/Info'),
            data: new URLSearchParams({ ids: itemId }).toString(),
            contentType: 'application/x-www-form-urlencoded; charset=UTF-8',
            dataType: 'json'
        });
        return !info.FileCount;
    } catch (err) {
        console.error('[videoDownload] failed to check the file', err);
        return false;
    }
}

async function askForSize(options) {
    try {
        return await actionSheet.show({
            title: globalize.translate('DownloadVideo'),
            items: options.map(option => {
                const size = getReadableSize(option.Size, option.Size < 1024 ** 3 ? 0 : 1);
                const isOriginal = option.Id === ORIGINAL;
                return {
                    id: option.Id,
                    name: isOriginal ? globalize.translate('DownloadOriginal', getSizeName(option)) : getSizeName(option),
                    asideText: isOriginal ? size : globalize.translate('DownloadAboutSize', size)
                };
            })
        });
    } catch {
        return null; // Cancelled
    }
}

/** Shows the progress until the file is ready. Closing the window stops the conversion. */
async function prepare(apiClient, itemId, option) {
    const url = getUrl(apiClient, itemId, 'Converted', { size: option.Id });
    const statusUrl = getUrl(apiClient, itemId, 'Converted/Status', { size: option.Id });
    const start = () => apiClient.ajax({ type: 'POST', url, dataType: 'json' });

    let status = await start();
    if (status.State === 'Ready') return status;

    const dialog = dialogHelper.createDialog({ removeOnClose: true, scrollY: false });
    dialog.classList.add('videoDownloadDialog');
    dialog.innerHTML = `
        <h2 class="videoDownloadTitle"></h2>
        <progress class="videoDownloadProgress" max="100" value="0"></progress>
        <p class="videoDownloadText" aria-live="polite"></p>
        <button is="emby-button" type="button" class="raised videoDownloadCancel"></button>`;
    dialog.querySelector('.videoDownloadTitle').textContent = globalize.translate('DownloadPreparing', getSizeName(option));
    const cancelButton = dialog.querySelector('.videoDownloadCancel');
    cancelButton.textContent = globalize.translate('ButtonCancel');
    cancelButton.addEventListener('click', () => dialogHelper.close(dialog));

    let isOpen = true;
    let wake;
    const closed = dialogHelper.open(dialog).then(() => {
        isOpen = false;
        wake?.();
    });

    let startedAt;
    let isFirst = true;
    let lost = 0;
    const isUnfinished = () => status.State === 'Queued' || status.State === 'Converting';
    while (isOpen && isUnfinished()) {
        if (status.State === 'Queued') {
            // Every conversion is queued for a moment
            dialog.querySelector('.videoDownloadText').textContent = isFirst ? '' : globalize.translate('DownloadWaiting');
        } else {
            startedAt ??= Date.now();
            dialog.querySelector('.videoDownloadProgress').value = status.Progress;
            dialog.querySelector('.videoDownloadText').textContent = [
                `${Math.floor(status.Progress)}%`,
                getTimeLeft(status.Progress, Date.now() - startedAt)
            ].filter(Boolean).join(' · ');
        }

        isFirst = false;
        await new Promise(resolve => {
            wake = resolve;
            setTimeout(resolve, POLL_INTERVAL);
        });
        if (!isOpen) break;

        try {
            status = await apiClient.getJSON(statusUrl);
            lost = 0;
        } catch (err) {
            // The server gives up when it is restarted, or when nobody asked for a long time
            if (err?.status === 404) {
                status = await start();
                startedAt = undefined;
            } else if (++lost > MAX_LOST_POLLS) {
                throw err;
            }
        }
    }

    if (isOpen) {
        dialogHelper.close(dialog);
        await Promise.race([
            closed,
            new Promise(resolve => {
                setTimeout(resolve, MAX_CLOSE_TIME);
            })
        ]);
        return status;
    }

    // Cancelled, but it may have become ready in the last second
    if (isUnfinished()) {
        apiClient.ajax({ type: 'DELETE', url }).catch(err => console.error('[videoDownload] failed to cancel', err));
    }
    return null;
}

/**
 * Lets the user choose the size of a video, and prepares it.
 * @param {string} serverId The server.
 * @param {string} itemId The item, of any type.
 * @param {Function} [onAsk] Called before a window opens.
 * @returns {Promise<{isCancelled?: boolean, url?: string, suffix?: string}>} Without url, the original is wanted.
 */
export async function chooseVideoSize(serverId, itemId, onAsk) {
    const apiClient = ServerConnections.getApiClient(serverId);
    const options = await getOptions(apiClient, itemId);
    if (options.length && await isMissing(apiClient, itemId)) {
        onAsk?.();
        await alert(globalize.translate('MessageDownloadFilesMissing'));
        return { isCancelled: true };
    }

    if (options.length < 2) return {};

    onAsk?.();
    const id = await askForSize(options);
    if (!id) return { isCancelled: true };
    if (id === ORIGINAL) return {};

    let status;
    try {
        status = await prepare(apiClient, itemId, options.find(option => option.Id === id));
    } catch (err) {
        console.error('[videoDownload] failed to prepare the file', err);
        document.querySelectorAll('.videoDownloadDialog').forEach(dialog => {
            dialogHelper.close(dialog);
        });
        await alert(globalize.translate(err?.status === 429 ? 'DownloadTooMany' : 'DownloadPrepareFailed'));
        return { isCancelled: true };
    }

    if (!status) return { isCancelled: true };
    if (status.State !== 'Ready') {
        await alert(globalize.translate(status.State === 'NoSpace' ? 'DownloadNoSpace' : 'DownloadPrepareFailed'));
        return { isCancelled: true };
    }

    toast(globalize.translate('DownloadReady', getReadableSize(status.Size, 0)));
    return {
        url: getUrl(apiClient, itemId, 'Converted', { size: id, ApiKey: apiClient.accessToken() }),
        suffix: ` ${id}.mp4`
    };
}
