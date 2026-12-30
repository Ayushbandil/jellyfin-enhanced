import { ServerConnections } from 'lib/jellyfin-apiclient';

import shell from './shell';

/**
 * The Android app downloads files into a folder that the gallery does not show, and ignores folders and selections.
 * The browser saves everything in the Downloads folder.
 */
export function isAndroidApp() {
    return !!window.NativeInterface && !!window.NativeShell?.openUrl;
}

/** Opens a page in the phone's browser that downloads the items as one zip file, for selections that do not fit in a URL. */
export function openZipPage(serverId, ids) {
    const params = new URLSearchParams({
        token: ServerConnections.getApi(serverId).accessToken,
        ids: ids.join(',')
    });
    shell.openUrl(new URL('assets/download.html', window.location.href.split('#')[0]).href + `#${params}`);
}
