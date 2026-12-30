import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';

import browser from './browser';
import multiDownload from './multiDownload';
import shell from './shell';

/** More files than this are only offered as one ZIP file, because the Android app can't hand over a longer list. */
const MAX_SEPARATE_FILES = 5000;

/** Longer lists do not fit in a URL. */
const MAX_IDS_IN_QUERY = 100;

/** Movies and episodes can have other files, such as subtitles, that only the ZIP file includes. */
const GALLERY_TYPES = [ 'Photo', 'Video' ];

/**
 * The Android app downloads single files into a folder that the gallery does not show, and ignores folders and selections.
 * The browser saves everything in the Downloads folder.
 */
export function isAndroidApp() {
    return !!window.NativeInterface && !!window.NativeShell?.openUrl;
}

/** Checks if the browser can save several files at once in a place where the gallery finds them. */
export function canSaveSeparateFiles() {
    return isAndroidApp() || !!browser.android && !browser.tv;
}

/** Opens the download page in the phone's browser. */
export function openDownloadPage(serverId, ids, type) {
    const params = new URLSearchParams({
        type,
        token: ServerConnections.getApi(serverId).accessToken,
        ids: ids.join(',')
    });
    const url = new URL('assets/download.html', window.location.href.split('#')[0]).href + `#${params}`;
    if (isAndroidApp()) {
        shell.openUrl(url);
    } else if (!window.open(url, '_blank')) {
        // The browser blocks new tabs when the tap was too long ago
        window.location.href = url;
    }
}

/**
 * Finds the photos and videos of a selection.
 * @param {string} serverId The server.
 * @param {string[]} itemIds The items. Folders include everything inside them.
 * @param {number} fileCount The number of files that the ZIP file would have.
 * @param {string} [mediaType] Only includes files of this type.
 * @returns {Promise<string[]|null>} The files, or null if they can't be saved one by one.
 */
export async function getSeparateFiles(serverId, itemIds, fileCount, mediaType) {
    // The ZIP file can also have a poster and more for each video
    if (!canSaveSeparateFiles() || fileCount > 5 * MAX_SEPARATE_FILES || itemIds.length > MAX_SEPARATE_FILES) return null;

    try {
        const apiClient = ServerConnections.getApiClient(serverId);
        const userId = apiClient.getCurrentUserId();
        const selected = [];
        for (let i = 0; i < itemIds.length; i += MAX_IDS_IN_QUERY) {
            const { Items } = await apiClient.getItems(userId, { Ids: itemIds.slice(i, i + MAX_IDS_IN_QUERY).join(',') });
            selected.push(...Items);
        }
        if (selected.length !== itemIds.length) return null;

        const files = selected.filter(item => !item.IsFolder);
        for (const folder of selected.filter(item => item.IsFolder)) {
            const { Items } = await apiClient.getItems(userId, {
                ParentId: folder.Id,
                Recursive: true,
                MediaTypes: mediaType || 'Photo,Video',
                EnableImages: false,
                EnableUserData: false,
                Limit: MAX_SEPARATE_FILES + 1
            });
            for (const item of Items) files.push(item);
        }

        const ids = new Set(files.map(item => item.Id));
        const canSave = ids.size > 0 && ids.size <= MAX_SEPARATE_FILES && files.every(item => GALLERY_TYPES.includes(item.Type));
        return canSave ? Array.from(ids) : null;
    } catch (err) {
        console.error('[phoneDownload] failed to list the files', err);
        return null;
    }
}

/** Saves files one by one. Several files need the download page, because Chrome can lose files when it asks for their names. */
export function saveSeparateFiles(serverId, ids) {
    if (ids.length > 1) {
        openDownloadPage(serverId, ids, 'files');
        return;
    }

    const url = getLibraryApi(ServerConnections.getApi(serverId)).getDownloadUrl({ itemId: ids[0] });
    if (isAndroidApp()) {
        shell.openUrl(url);
    } else {
        multiDownload([ url ]);
    }
}
