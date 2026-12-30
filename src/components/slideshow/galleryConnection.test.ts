import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('lib/jellyfin-apiclient', () => ({
    ServerConnections: {
        currentApiClient: () => ({ getUrl: (path: string) => `http://server/${path}`, accessToken: () => 'token' })
    }
}));

import { addSpeedSample, isConnectionSlow, measureConnection, resetConnection } from './galleryConnection';

/** Adds a part of one megabyte that was sent with this many megabits per second. */
const add = (mbps: number) => addSpeedSample(1000000, 8000 / mbps);

/** Answers the test with this many bytes every 10 ms. */
const answer = (chunk: number, count: number) => vi.stubGlobal('fetch', vi.fn(async (_url: string, { signal }: RequestInit) => {
    let sent = 0;
    return {
        ok: true,
        body: {
            getReader: () => ({
                read: () => new Promise((resolve, reject) => {
                    signal!.addEventListener('abort', () => reject(new DOMException('', 'AbortError')));
                    setTimeout(() => resolve(sent++ < count ? { value: new Uint8Array(chunk) } : { done: true }), 10);
                })
            })
        }
    };
}));

describe('galleryConnection', () => {
    beforeEach(() => {
        vi.useFakeTimers();
        resetConnection();
    });
    afterEach(() => {
        vi.useRealTimers();
        vi.unstubAllGlobals();
    });

    it('is not slow as long as nothing is known', () => {
        expect(isConnectionSlow()).toBe(false);
    });

    it('needs a clearly faster connection to leave the lower quality', () => {
        add(12);
        expect(isConnectionSlow()).toBe(true);
        add(18);
        expect(isConnectionSlow()).toBe(true);
        add(30);
        expect(isConnectionSlow()).toBe(false);
    });

    it('does not get slow because of a single part', () => {
        add(50);
        add(5);
        expect(isConnectionSlow()).toBe(false);
        for (let i = 0; i < 4; i++) add(5);
        expect(isConnectionSlow()).toBe(true);
    });

    it('ignores small files and forgets old results', () => {
        addSpeedSample(5000, 1000);
        expect(isConnectionSlow()).toBe(false);
        add(5);
        vi.advanceTimersByTime(11 * 60 * 1000);
        expect(isConnectionSlow()).toBe(false);
    });

    it.each([ [ 10000, true ], [ 40000, false ], [ 500, true ] ])('measures %i bytes every 10 ms', async (chunk, slow) => {
        answer(chunk, 1000000 / chunk);
        const measuring = measureConnection();
        await vi.advanceTimersByTimeAsync(400);
        await measuring;
        expect(isConnectionSlow()).toBe(slow);
        await measureConnection();
        expect(fetch).toHaveBeenCalledTimes(1);
    });

    it('does not wait for a server that does not answer', async () => {
        vi.stubGlobal('fetch', vi.fn((_url: string, { signal }: RequestInit) => new Promise((_resolve, reject) => {
            signal!.addEventListener('abort', () => reject(new DOMException('', 'AbortError')));
        })));
        const measuring = measureConnection();
        await vi.advanceTimersByTimeAsync(1100);
        await measuring;
        expect(isConnectionSlow()).toBe(false);
    });
});
