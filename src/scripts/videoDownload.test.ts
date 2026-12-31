import { beforeEach, describe, expect, it, vi } from 'vitest';

vi.mock('lib/globalize', () => ({ default: { translate: (key: string, value: unknown) => `${key} ${value}` } }));
vi.mock('lib/jellyfin-apiclient', () => ({ ServerConnections: {} }));
vi.mock('components/actionSheet/actionSheet', () => ({ default: {} }));
vi.mock('components/alert', () => ({ default: vi.fn() }));
vi.mock('components/dialogHelper/dialogHelper', () => ({ default: {} }));
vi.mock('components/loading/loading', () => ({ default: {} }));
vi.mock('components/toast/toast', () => ({ default: vi.fn() }));
vi.mock('elements/emby-button/emby-button', () => ({}));

import { getSizeName, getTimeLeft } from './videoDownload';

describe('videoDownload', () => {
    beforeEach(() => vi.clearAllMocks());

    it.each([
        [3840, 2160, 60, '4K 60'],
        [2160, 3840, 60, '4K 60'],
        [4096, 2160, 24, '4K 24'],
        [2704, 1520, 240, '2.7K 240'],
        [5312, 2988, 60, '5.3K 60'],
        [2560, 1440, 30, '1440p 30'],
        [1080, 1920, 30, '1080p 30'],
        [1280, 720, 0, '720p']
    ])('names %d x %d at %d', (Width, Height, FrameRate, name) => {
        expect(getSizeName({ Width, Height, FrameRate })).toBe(name);
    });

    it('estimates the time that is left', () => {
        expect(getTimeLeft(1, 10000)).toBe('');
        expect(getTimeLeft(50, 1000)).toBe('');
        expect(getTimeLeft(50, 12000)).toBe('DownloadSecondsLeft 15');
        expect(getTimeLeft(99, 9000)).toBe('DownloadSecondsLeft 5');
        expect(getTimeLeft(50, 60000)).toBe('DownloadMinuteLeft 1');
        expect(getTimeLeft(10, 60000)).toBe('DownloadMinutesLeft 9');
    });
});
