import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';

import multiDownload from './multiDownload';
import { isAndroidApp } from './phoneDownload';
import shell from './shell';
import { chooseVideoSize } from './videoDownload';

/**
 * Downloads files. A single video asks for its size first if it can be made smaller.
 * @param {object[]} items The files.
 * @param {Function} [onAsk] Called before a window opens, not if the download starts right away.
 * @returns {Promise<boolean>} True if the download was started.
 */
export async function download(items, onAsk) {
    let isConverted = false;
    if (items.length === 1 && !items[0].isZip) {
        const [ item ] = items;
        const { isCancelled, url, suffix } = await chooseVideoSize(item.serverId, item.itemId, onAsk);
        if (isCancelled) return false;
        if (url) {
            isConverted = true;
            items = [{ ...item, url, filename: (item.filename || item.title || 'video').replace(/\.[^.]*$/, '') + suffix }];
        }
    }

    startDownload(items, isConverted);
    return true;
}

function startDownload(items, isConverted) {
    if (items.length === 1 && isAndroidApp()) {
        // The app hides its files from the gallery, the browser saves them in the Downloads folder
        const [ { itemId, serverId, isZip, url } ] = items;
        shell.openUrl(isZip || isConverted ? url : getLibraryApi(ServerConnections.getApi(serverId)).getDownloadUrl({ itemId }));
        return;
    }

    if (!shell.downloadFiles(items)) {
        multiDownload(items.map(function (item) {
            return item.url;
        }));
    }
}
