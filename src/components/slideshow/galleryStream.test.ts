import { describe, expect, it, vi } from 'vitest';

vi.mock('lib/jellyfin-apiclient', () => ({ ServerConnections: {} }));
vi.mock('scripts/browserDeviceProfile', () => ({ default: () => ({}) }));
vi.mock('../htmlMediaHelper', () => ({ enableHlsJsPlayer: () => true }));

import { createLoader, getPartUrls, getSavedPosition } from './galleryStream';

const PLAYLIST = '#EXTM3U\n#EXTINF:3.0, nodesc\nmain/0.ts?a=1\n#EXTINF:3.0, nodesc\nmain/1.ts?a=1\n#EXTINF:1.5, nodesc\nmain/2.ts?a=1\n#EXT-X-ENDLIST';
const URL = 'https://server/videos/x/main.m3u8?b=2';

describe('getPartUrls', () => {
    it('starts at the position', () => {
        expect(getPartUrls(PLAYLIST, URL, 0, 2)).toEqual(['https://server/videos/x/main/0.ts?a=1', 'https://server/videos/x/main/1.ts?a=1']);
        expect(getPartUrls(PLAYLIST, URL, 3, 2)).toEqual(['https://server/videos/x/main/1.ts?a=1', 'https://server/videos/x/main/2.ts?a=1']);
        expect(getPartUrls(PLAYLIST, URL, 7, 2)).toEqual(['https://server/videos/x/main/2.ts?a=1']);
    });
});

describe('getSavedPosition', () => {
    it('starts again when the video was nearly over', () => {
        const item = (position: number) => ({ RunTimeTicks: 100e7, UserData: { PlaybackPositionTicks: position * 1e7 } });
        expect(getSavedPosition(item(40))).toBe(40);
        expect(getSavedPosition(item(99))).toBe(0);
        expect(getSavedPosition({ RunTimeTicks: 100e7 })).toBe(0);
    });
});

describe('createLoader', () => {
    class Loader {
        stats: Record<string, unknown> = {};
        context: unknown;
        load(context: { url: string }, _config: unknown, { onSuccess }: { onSuccess: (response: object) => void }) {
            onSuccess({ url: context.url, data: 'server' });
        }
        abort() { /* nothing to stop */ }
        destroy() { /* nothing to stop */ }
    }
    const load = async (files: Map<string, Promise<unknown>>, url: string, abort = false) => {
        const PreparedLoader = createLoader(Loader, files);
        const loader = new PreparedLoader();
        const onSuccess = vi.fn();
        loader.load({ url }, {}, { onSuccess });
        if (abort) loader.abort();
        await new Promise(resolve => {
            setTimeout(resolve);
        });
        return onSuccess.mock.calls.map(([ response ]) => response.data);
    };

    it('uses a prepared file once, and asks the server for others', async () => {
        const files = new Map([[ 'a', Promise.resolve('ready') ]]);
        expect(await load(files, 'a')).toEqual(['ready']);
        expect(await load(files, 'a')).toEqual(['server']);
        expect(await load(files, 'b')).toEqual(['server']);
    });

    it('asks the server if the preparation failed', async () => {
        const file = Promise.reject(new Error('gone'));
        file.catch(() => { /* handled by the loader */ });
        expect(await load(new Map([[ 'a', file ]]), 'a')).toEqual(['server']);
    });

    it('does not answer after it was stopped', async () => {
        expect(await load(new Map([[ 'a', Promise.resolve('ready') ]]), 'a', true)).toEqual([]);
    });
});
