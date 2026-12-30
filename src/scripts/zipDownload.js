import { AUTHORIZATION_PARAMETER } from '@jellyfin/sdk/lib/constants';
import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';

import alert from 'components/alert';
import { appHost } from 'components/apphost';
import confirm from 'components/confirm/confirm';
import loading from 'components/loading/loading';
import toast from 'components/toast/toast';
import { AppFeature } from 'constants/appFeature';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import { isDownloadableContainer } from 'utils/downloadAll';
import { getReadableSize } from 'utils/file';

import { download } from './fileDownloader';
import { isAndroidApp, openZipPage } from './phoneDownload';

/** Downloads above this size get a stronger warning. */
const LARGE_DOWNLOAD_BYTES = 20 * 1024 * 1024 * 1024;

/** Longer selections do not fit in a URL. */
const MAX_IDS_IN_URL = 200;

/**
 * Checks if everything inside an item can be downloaded.
 * @param {object} [item] The item.
 * @param {object} [user] The current user.
 * @returns {boolean} True if the user can download the item's contents.
 */
export function canDownloadAll(item, user) {
    return !!user?.Policy?.EnableContentDownloading
        && appHost.supports(AppFeature.FileDownload)
        && isDownloadableContainer(item);
}

function submitForm(url, ids) {
    const form = document.createElement('form');
    form.method = 'post';
    form.action = url;
    form.style.display = 'none';

    const input = document.createElement('input');
    input.type = 'hidden';
    input.name = 'ids';
    input.value = ids;
    form.appendChild(input);

    document.body.appendChild(form);
    form.submit();
    form.remove();
}

function getConfirmOptions({ FileCount, SkippedCount, TotalSize }, name) {
    const lines = [
        globalize.translate(
            FileCount === 1 ? 'DownloadZipSizeOne' : 'DownloadZipSize',
            FileCount.toLocaleString(globalize.getCurrentDateTimeLocale()),
            TotalSize > 0 ? getReadableSize(TotalSize) : '0 Bytes'
        )
    ];

    if (SkippedCount > 0) {
        lines.push(globalize.translate('DownloadZipSkipped', SkippedCount));
    }

    const isLarge = TotalSize >= LARGE_DOWNLOAD_BYTES;
    if (isLarge) {
        lines.push(globalize.translate('DownloadZipLargeWarning'));
    }

    return {
        title: name || globalize.translate('Download'),
        text: lines.join(' '),
        confirmText: globalize.translate('Download'),
        primary: isLarge ? 'delete' : undefined
    };
}

/**
 * Downloads a selection. One file is downloaded as it is, several items as one zip file.
 * Only a whole folder or library shows its size and asks first.
 * @param {object} options
 * @param {string[]} options.itemIds The items. Folders include everything inside them.
 * @param {string} options.serverId The server.
 * @param {string} [options.name] The name of the item, if there is only one.
 * @param {string} [options.mediaType] Only includes files of this type, 'Photo' or 'Video'.
 * @returns {Promise<boolean>} True if the download was started.
 */
export async function downloadAsZip({ itemIds, serverId, name, mediaType }) {
    const apiClient = ServerConnections.getApiClient(serverId);
    const api = ServerConnections.getApi(serverId);
    const ids = itemIds.join(',');
    const type = mediaType ? { mediaType } : {};

    let info;
    loading.show();
    try {
        info = await apiClient.ajax({
            type: 'POST',
            url: apiClient.getUrl('Items/Download/Zip/Info'),
            data: new URLSearchParams({ ids, ...type }).toString(),
            contentType: 'application/x-www-form-urlencoded; charset=UTF-8',
            dataType: 'json'
        });
    } catch (err) {
        console.error('[zipDownload] failed to get the download size', err);
        toast(globalize.translate('ErrorDefault'));
        return false;
    } finally {
        loading.hide();
    }

    if (!info.FileCount) {
        await alert(globalize.translate(info.SkippedCount ? 'MessageDownloadFilesMissing' : 'MessageNothingToDownload'));
        return false;
    }

    const item = itemIds.length === 1 ? await apiClient.getItem(apiClient.getCurrentUserId(), itemIds[0]) : null;
    if (item && !item.IsFolder && info.FileCount === 1) {
        download([{
            url: getLibraryApi(api).getDownloadUrl({ itemId: item.Id }),
            itemId: item.Id,
            serverId,
            title: item.Name,
            filename: item.Path?.replace(/^.*[\\/]/, '')
        }]);
        return true;
    }

    const confirmOptions = getConfirmOptions(info, name);
    if (item) {
        try {
            await confirm(confirmOptions);
        } catch {
            return false; // Cancelled
        }
    } else if (!isAndroidApp()) {
        toast(confirmOptions.text);
    }

    if (isAndroidApp() && itemIds.length > MAX_IDS_IN_URL) {
        openZipPage(serverId, itemIds);
        return true;
    }

    const authorization = { [AUTHORIZATION_PARAMETER]: api.accessToken };
    if (itemIds.length <= MAX_IDS_IN_URL) {
        const title = name || globalize.translate('Download');
        download([{
            url: api.getUri('/Items/Download/Zip', { ids, ...type, ...authorization }),
            itemId: itemIds[0],
            serverId,
            title,
            filename: `${title}.zip`,
            isZip: true
        }]);
    } else {
        submitForm(api.getUri('/Items/Download/Zip', authorization), ids);
    }

    return true;
}

/**
 * Shows the Download All buttons of a library page if the user can download the library.
 * @param {HTMLElement} page The element that contains the buttons.
 * @param {string} libraryId The library.
 */
export async function initDownloadAllButtons(page, libraryId) {
    const buttons = page.querySelectorAll('.btnDownloadAll');
    if (!buttons.length || !libraryId) return;

    try {
        const apiClient = ServerConnections.currentApiClient();
        const [ item, user ] = await Promise.all([
            apiClient.getItem(apiClient.getCurrentUserId(), libraryId),
            apiClient.getCurrentUser()
        ]);
        if (!canDownloadAll(item, user)) return;

        for (const button of buttons) {
            button.addEventListener('click', () => {
                downloadAsZip({ itemIds: [ item.Id ], serverId: item.ServerId, name: item.Name });
            });
            button.classList.remove('hide');
        }
    } catch (err) {
        console.error('[zipDownload] failed to set up the download buttons', err);
    }
}
