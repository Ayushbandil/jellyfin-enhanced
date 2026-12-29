import { AUTHORIZATION_PARAMETER } from '@jellyfin/sdk/lib/constants';
import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';
import { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';

import alert from 'components/alert';
import { appHost } from 'components/apphost';
import confirm from 'components/confirm/confirm';
import loading from 'components/loading/loading';
import toast from 'components/toast/toast';
import { AppFeature } from 'constants/appFeature';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import { getReadableSize } from 'utils/file';

import { download } from './fileDownloader';

/** Item types that can be downloaded with everything inside them. */
const DOWNLOAD_ALL_TYPES = [
    BaseItemKind.BoxSet,
    BaseItemKind.CollectionFolder,
    BaseItemKind.Folder,
    BaseItemKind.MusicAlbum,
    BaseItemKind.PhotoAlbum,
    BaseItemKind.Playlist,
    BaseItemKind.Season,
    BaseItemKind.Series,
    BaseItemKind.UserView
];

/** Downloads above this size get a stronger warning. */
const LARGE_DOWNLOAD_BYTES = 20 * 1024 * 1024 * 1024;

/** Longer selections do not fit in a URL. */
const MAX_IDS_IN_URL = 50;

/**
 * Checks if everything inside an item can be downloaded.
 * @param {object} [item] The item.
 * @param {object} [user] The current user.
 * @returns {boolean} True if the user can download the item's contents.
 */
export function canDownloadAll(item, user) {
    return !!item
        && !!user?.Policy?.EnableContentDownloading
        && appHost.supports(AppFeature.FileDownload)
        && DOWNLOAD_ALL_TYPES.includes(item.Type)
        && item.CollectionType !== CollectionType.Livetv;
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

function getConfirmOptions({ FileCount, SkippedCount, TotalSize }) {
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
        title: globalize.translate(isLarge ? 'HeaderLargeDownload' : 'Download'),
        text: lines.join('\n\n'),
        confirmText: globalize.translate('Download'),
        primary: isLarge ? 'delete' : undefined
    };
}

/**
 * Shows the size of the items and downloads them as one zip file if the user agrees.
 * @param {object} options
 * @param {string[]} options.itemIds The items. Folders include everything inside them.
 * @param {string} options.serverId The server.
 * @param {string} [options.name] The name of the item, if there is only one.
 * @returns {Promise<boolean>} True if the download was started.
 */
export async function downloadAsZip({ itemIds, serverId, name }) {
    const apiClient = ServerConnections.getApiClient(serverId);
    const api = ServerConnections.getApi(serverId);
    const ids = itemIds.join(',');

    let info;
    loading.show();
    try {
        info = await apiClient.ajax({
            type: 'POST',
            url: apiClient.getUrl('Items/Download/Zip/Info'),
            data: new URLSearchParams({ ids }).toString(),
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
        await alert(globalize.translate('MessageNothingToDownload'));
        return false;
    }

    try {
        await confirm(getConfirmOptions(info));
    } catch {
        // Cancelled
        return false;
    }

    const authorization = { [AUTHORIZATION_PARAMETER]: api.accessToken };
    if (itemIds.length <= MAX_IDS_IN_URL) {
        const title = name || globalize.translate('Download');
        download([{
            url: api.getUri('/Items/Download/Zip', { ids, ...authorization }),
            itemId: itemIds[0],
            serverId,
            title,
            filename: `${title}.zip`
        }]);
    } else {
        submitForm(api.getUri('/Items/Download/Zip', authorization), ids);
    }

    return true;
}
