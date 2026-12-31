
import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';

import alert from 'components/alert';
import confirm from 'components/confirm/confirm';
import { appRouter } from 'components/router/appRouter';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';

function alertText(options) {
    return alert(options);
}

function getDeletionConfirmContent(item) {
    if (item.Type === BaseItemKind.Series) {
        const totalEpisodes = item.RecursiveItemCount;
        return {
            title: globalize.translate('HeaderDeleteSeries'),
            text: globalize.translate('ConfirmDeleteSeries', totalEpisodes),
            confirmText: globalize.translate('DeleteEntireSeries', totalEpisodes),
            primary: 'delete'
        };
    }

    if (item.Type === BaseItemKind.BoxSet) {
        return {
            title: globalize.translate('HeaderDeleteCollection'),
            text: globalize.translate('ConfirmDeleteCollection'),
            confirmText: globalize.translate('Delete'),
            primary: 'delete'
        };
    }

    if (item.Type === BaseItemKind.Playlist) {
        return {
            title: globalize.translate('HeaderDeletePlaylist'),
            text: globalize.translate('ConfirmDeletePlaylist'),
            confirmText: globalize.translate('Delete'),
            primary: 'delete'
        };
    }

    return {
        title: globalize.translate('HeaderDeleteItem'),
        text: globalize.translate('ConfirmDeleteItemByName', item.Name),
        confirmText: globalize.translate('Delete'),
        primary: 'delete'
    };
}

/** Whether deleting an item moves its files to Jellyfin Deleted. Collections and playlists are only lists. */
export const isLibraryFile = item => (
    ![ BaseItemKind.BoxSet, BaseItemKind.Playlist ].includes(item.Type)
    && !item.ChannelId
    && item.LocationType === 'FileSystem'
);

export function deleteItem(options) {
    const item = options.item;
    const parentId = item.SeasonId || item.SeriesId || item.ParentId;

    const apiClient = ServerConnections.getApiClient(item.ServerId);
    const onDeleted = function () {
        if (options.navigate) {
            if (parentId) {
                appRouter.showItem(parentId, item.ServerId);
            } else {
                appRouter.goHome();
            }
        }
    };

    if (isLibraryFile(item)) {
        return import('components/files/fileManager')
            .then(({ deleteFiles }) => deleteFiles(item.ServerId, [item.Id], item.Name))
            .then(isDeleted => (isDeleted ? onDeleted() : Promise.reject(new Error('Not deleted'))));
    }

    return confirm(getDeletionConfirmContent(item)).then(function () {
        return apiClient.deleteItem(item.Id).then(onDeleted, function (err) {
            const result = function () {
                return Promise.reject(err);
            };

            return alertText(globalize.translate('ErrorDeletingItem')).then(result, result);
        });
    });
}

export function deleteLyrics (item) {
    return confirm({
        title: globalize.translate('HeaderDeleteLyrics'),
        text: globalize.translate('ConfirmDeleteLyrics'),
        confirmText: globalize.translate('Delete'),
        primary: 'delete'
    }).then(() => {
        const apiClient = ServerConnections.getApiClient(item.ServerId);
        return apiClient.ajax({
            url: apiClient.getUrl('Audio/' + item.Id + '/Lyrics'),
            type: 'DELETE'
        }).catch((err) => {
            const result = function () {
                return Promise.reject(err);
            };

            return alertText(globalize.translate('ErrorDeletingLyrics')).then(result, result);
        });
    });
}

export default {
    deleteItem,
    deleteLyrics
};
