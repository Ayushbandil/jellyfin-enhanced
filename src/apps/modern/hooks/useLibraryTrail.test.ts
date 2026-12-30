import { describe, expect, it, vi } from 'vitest';

import { getNextTrail, isOnTrail, type LibraryTrail } from './useLibraryTrail';

vi.mock('apps/modern/features/libraries/utils/path', () => ({
    isDetailsPath: (path: string) => path === '/details',
    isLibraryPath: (path: string) => path === '/homevideos'
}));

const go = (...urls: string[]) => urls.reduce<LibraryTrail | undefined>((trail, url) => {
    const [ pathname, search ] = url.split('?');
    return getNextTrail(trail, { pathname, search });
}, undefined);

describe('library trail', () => {
    it('remembers the first folder that is opened from a library', () => {
        const trail = go('/homevideos?topParentId=inner', '/list?parentId=a', '/list?parentId=b');
        expect(trail).toEqual({ libraryId: 'inner', childId: 'a', isLibraryPage: false });
        expect(isOnTrail(trail, 'a', [])).toBe(true);
        expect(isOnTrail(trail, 'b', [ 'a', 'outer' ])).toBe(true);
        expect(isOnTrail(trail, 'c', [ 'outer' ])).toBe(false);
    });

    it('starts again when another library or folder is opened', () => {
        expect(go('/homevideos?topParentId=inner', '/list?parentId=a', '/homevideos?topParentId=outer', '/list?parentId=s'))
            .toMatchObject({ libraryId: 'outer', childId: 's' });
        expect(go('/homevideos?topParentId=inner', '/list?parentId=a', '/homevideos?topParentId=inner', '/details?id=c'))
            .toMatchObject({ libraryId: 'inner', childId: 'c' });
    });

    it('does not count folders that are opened from other pages', () => {
        const trail = go('/homevideos?topParentId=inner', '/home', '/list?parentId=a');
        expect(trail).toEqual({ libraryId: 'inner', childId: undefined, isLibraryPage: false });
        expect(isOnTrail(trail, 'a', [ 'outer' ])).toBe(false);
    });

    it('has no trail before a library is opened', () => {
        expect(go('/home', '/list?parentId=a')).toBeUndefined();
        expect(isOnTrail(undefined, 'a', [])).toBe(false);
    });
});
