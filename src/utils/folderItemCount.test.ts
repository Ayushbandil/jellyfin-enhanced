import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';
import { describe, expect, it } from 'vitest';

import { getFolderItemCount } from './folderItemCount';

describe('getFolderItemCount', () => {
    it.each([
        BaseItemKind.Folder, BaseItemKind.PhotoAlbum, BaseItemKind.CollectionFolder, BaseItemKind.Series,
        BaseItemKind.Season, BaseItemKind.BoxSet, BaseItemKind.Playlist
    ])('returns the total of a %s', Type => {
        expect(getFolderItemCount({ Type, RecursiveItemCount: 5 })).toBe(5);
    });

    it('shows 0 for an empty folder, but not for a library without files of its own', () => {
        expect(getFolderItemCount({ Type: BaseItemKind.Folder, RecursiveItemCount: 0 })).toBe(0);
        expect(getFolderItemCount({ Type: BaseItemKind.CollectionFolder, RecursiveItemCount: 0 })).toBeUndefined();
    });

    it('returns nothing for a folder that was loaded without its total', () => {
        expect(getFolderItemCount({ Type: BaseItemKind.PhotoAlbum })).toBeUndefined();
    });

    it.each([ BaseItemKind.Movie, BaseItemKind.Photo, BaseItemKind.Video ])('returns nothing for a %s', Type => {
        expect(getFolderItemCount({ Type, RecursiveItemCount: 5 })).toBeUndefined();
    });
});
