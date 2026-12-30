import { describe, expect, it, vi } from 'vitest';

vi.mock('lib/jellyfin-apiclient', () => ({ ServerConnections: {} }));
vi.mock('scripts/browserDeviceProfile', () => ({ default: () => ({}) }));
vi.mock('../htmlMediaHelper', () => ({ enableHlsJsPlayer: () => true }));

import { createLoader, getParts, getSavedPosition, leaveBeginning } from './galleryStream';

const PLAYLIST = '#EXTM3U\n#EXTINF:3.0, nodesc\nmain/0.ts?a=1\n#EXTINF:3.0, nodesc\nmain/1.ts?a=1\n#EXTINF:1.5, nodesc\nmain/2.ts?a=1\n#EXT-X-ENDLIST';
const URL = 'https://server/videos/x/main.m3u8?b=2';

describe('getParts', () => {
    const part = (index: number) => `https://server/videos/x/main/${index}.ts?a=1`;
    it('gets the parts between two positions', () => {
        expect(getParts(PLAYLIST, URL, 0, 6)).toEqual({ urls: [ part(0), part(1) ], end: 6 });
        expect(getParts(PLAYLIST, URL, 3, 6)).toEqual({ urls: [ part(1) ], end: 6 });
        expect(getParts(PLAYLIST, URL, 4, 7)).toEqual({ urls: [ part(1), part(2) ], end: 7.5 });
        expect(getParts(PLAYLIST, URL, 7, 13)).toEqual({ urls: [ part(2) ], end: 7.5 });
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

describe('leaveBeginning', () => {
    const isStopped = (time: number, isReady = false) => {
        /* eslint-disable-next-line compat/compat */
        const abortController = new AbortController();
        leaveBeginning({ isReady, startTime: 10, abortController }, time);
        return abortController.signal.aborted;
    };

    it('stops loading the beginning only after a jump away from it', () => {
        expect(isStopped(10)).toBe(false);
        expect(isStopped(14)).toBe(false);
        expect(isStopped(45)).toBe(true);
        expect(isStopped(2)).toBe(true);
        expect(isStopped(45, true)).toBe(false);
    });

    it('does nothing for a video that was not prepared', () => {
        expect(() => leaveBeginning({ source: null, files: new Map() }, 45)).not.toThrow();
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

    it('uses the prepared files, and asks the server for others', async () => {
        const files = new Map([[ 'a', Promise.resolve('ready') ]]);
        expect(await load(files, 'a')).toEqual(['ready']);
        expect(await load(files, 'a')).toEqual(['ready']);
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
