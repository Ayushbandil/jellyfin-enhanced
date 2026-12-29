import { BaseItemKind } from '@jellyfin/sdk/lib/generated-client/models/base-item-kind';
import { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';
import { describe, expect, it } from 'vitest';

import { LibraryRoutes } from 'apps/modern/features/libraries/constants/libraryRoutes';
import { LibraryTab } from 'types/libraryTab';

import { isDownloadableContainer, isLibraryContentTab } from './downloadAll';

describe('isDownloadableContainer', () => {
    const libraryTypes = Object.values(CollectionType).filter(type => type !== CollectionType.Livetv);

    it.each([ ...libraryTypes, undefined, 'a-type-added-later' as CollectionType ])('allows a %s library', type => {
        expect(isDownloadableContainer({ Type: BaseItemKind.CollectionFolder, IsFolder: true, CollectionType: type })).toBe(true);
    });

    it.each([ BaseItemKind.Folder, BaseItemKind.PhotoAlbum, BaseItemKind.Series, BaseItemKind.Season, BaseItemKind.BoxSet, BaseItemKind.MusicAlbum, BaseItemKind.Playlist ])('allows a %s', Type => {
        expect(isDownloadableContainer({ Type, IsFolder: true })).toBe(true);
    });

    it('does not allow live TV, channels and single files', () => {
        expect(isDownloadableContainer({ Type: BaseItemKind.UserView, IsFolder: true, CollectionType: CollectionType.Livetv })).toBe(false);
        expect(isDownloadableContainer({ Type: BaseItemKind.Channel, IsFolder: true })).toBe(false);
        expect(isDownloadableContainer({ Type: BaseItemKind.Movie, IsFolder: false })).toBe(false);
        expect(isDownloadableContainer(null)).toBe(false);
    });
});

describe('isLibraryContentTab', () => {
    const libraries = LibraryRoutes.filter(route => route.type !== CollectionType.Livetv);

    it.each(libraries)('includes the default tab of $path', ({ type, views }) => {
        const defaultView = views.find(view => view.isDefault);
        expect(defaultView).toBeDefined();
        expect(isLibraryContentTab(defaultView!.view, type)).toBe(true);
    });

    it('does not include tabs that show something else', () => {
        expect(isLibraryContentTab(LibraryTab.Favorites, CollectionType.Movies)).toBe(false);
        expect(isLibraryContentTab(LibraryTab.Collections, CollectionType.Movies)).toBe(false);
    });
});
