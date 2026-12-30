import { useEffect, useState } from 'react';
import { type Location, useLocation } from 'react-router-dom';

import { isDetailsPath, isLibraryPath } from 'apps/modern/features/libraries/utils/path';

const LIST_PATH = '/list';
const STORAGE_KEY = 'libraryTrail';

/** The library that was opened last, and the folder or item that was opened from its page. */
export interface LibraryTrail {
    libraryId: string
    childId?: string
    /** The current page is the page of the library itself. */
    isLibraryPage: boolean
}

/** Gets the trail after a navigation. Returns the same object when nothing changes. */
export const getNextTrail = (
    trail: LibraryTrail | undefined,
    { pathname, search }: Pick<Location, 'pathname' | 'search'>
): LibraryTrail | undefined => {
    const params = new URLSearchParams(search);

    if (isLibraryPath(pathname)) {
        const libraryId = params.get('topParentId');
        if (!libraryId) return undefined;
        if (trail?.isLibraryPage && trail.libraryId === libraryId) return trail;
        return { libraryId, isLibraryPage: true };
    }

    if (!trail?.isLibraryPage) return trail;

    const isItemPage = isDetailsPath(pathname) || pathname === LIST_PATH;
    const childId = isItemPage && (params.get('id') || params.get('parentId')) || undefined;
    return { libraryId: trail.libraryId, childId, isLibraryPage: false };
};

/** Checks that an item was reached through the library of the trail. */
export const isOnTrail = (
    trail: LibraryTrail | undefined,
    itemId: string | undefined,
    ancestorIds: (string | undefined)[]
) => (
    !!trail?.childId && (trail.childId === itemId || ancestorIds.includes(trail.childId))
);

const loadTrail = (): LibraryTrail | undefined => {
    try {
        return JSON.parse(sessionStorage.getItem(STORAGE_KEY) || 'null') || undefined;
    } catch {
        return undefined;
    }
};

/**
 * Remembers through which library the user reached a folder. When a library lies inside the folder of another one,
 * the server only links its folders to the outer library.
 */
export const useLibraryTrail = () => {
    const location = useLocation();
    const [ trail, setTrail ] = useState(loadTrail);

    useEffect(() => {
        setTrail(current => getNextTrail(current, location));
    }, [ location ]);

    useEffect(() => {
        try {
            sessionStorage.setItem(STORAGE_KEY, JSON.stringify(trail ?? null));
        } catch {
            // The trail only has to survive a reload when possible
        }
    }, [ trail ]);

    return trail;
};
