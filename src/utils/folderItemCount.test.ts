import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';
import { describe, expect, it } from 'vitest';

import { getFolderItemCount } from './folderItemCount';

describe('getFolderItemCount', () => {
    it.each([ BaseItemKind.Folder, BaseItemKind.PhotoAlbum ])('returns the total of a %s', Type => {
        expect(getFolderItemCount({ Type, RecursiveItemCount: 5 })).toBe(5);
        expect(getFolderItemCount({ Type, RecursiveItemCount: 0 })).toBe(0);
    });

    it('returns nothing for a folder that was loaded without its total', () => {
        expect(getFolderItemCount({ Type: BaseItemKind.PhotoAlbum })).toBeUndefined();
    });

    it.each([ BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.BoxSet, BaseItemKind.Video ])('returns nothing for a %s', Type => {
        expect(getFolderItemCount({ Type, RecursiveItemCount: 5 })).toBeUndefined();
    });
});
