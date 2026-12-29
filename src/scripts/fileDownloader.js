import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';

import multiDownload from './multiDownload';
import { isAndroidApp } from './phoneDownload';
import shell from './shell';

export function download(items) {
    if (items.length === 1 && isAndroidApp()) {
        // The app hides its files from the gallery, the browser saves them in the Downloads folder
        const [ { itemId, serverId, isZip, url } ] = items;
        shell.openUrl(isZip ? url : getLibraryApi(ServerConnections.getApi(serverId)).getDownloadUrl({ itemId }));
        return;
    }

    if (!shell.downloadFiles(items)) {
        multiDownload(items.map(function (item) {
            return item.url;
        }));
    }
}
