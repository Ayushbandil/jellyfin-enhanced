import { describe, expect, it } from 'vitest';

import { getQualityProfile, limitFrameRate, ORIGINAL_BITRATE, Quality, StallMonitor } from './galleryQuality';

describe('limitFrameRate', () => {
    it('replaces the limit with the exact frame rate', () => {
        expect(limitFrameRate('/a?MaxFramerate=61&b=1', Quality.P1080F60)).toBe('/a?MaxFramerate=60&b=1');
        expect(limitFrameRate('/a?b=1&MaxFramerate=31', Quality.P720F30)).toBe('/a?b=1&MaxFramerate=30');
    });

    it('keeps other frame rates', () => {
        expect(limitFrameRate('/a?MaxFramerate=29.97&b=61', Quality.P1080F60)).toBe('/a?MaxFramerate=29.97&b=61');
        expect(limitFrameRate('/a?MaxFramerate=61.5', Quality.P1080F60)).toBe('/a?MaxFramerate=61.5');
        expect(limitFrameRate('/a?MaxFramerate=61', Quality.Original)).toBe('/a?MaxFramerate=61');
    });
});

describe('getQualityProfile', () => {
    const profile = { CodecProfiles: [{ Type: 'Audio' }], TranscodingProfiles: [], DirectPlayProfiles: [{ Type: 'Video' }] };

    it('adds the limits and keeps what the browser can play', () => {
        const limited = getQualityProfile(profile, Quality.P720F30);
        expect(limited.MaxStreamingBitrate).toBe(4000000);
        expect(limited.DirectPlayProfiles).toEqual(profile.DirectPlayProfiles);
        expect(limited.CodecProfiles).toHaveLength(2);
        expect(limited.TranscodingProfiles).toHaveLength(1);
        expect(profile.CodecProfiles).toHaveLength(1);
    });

    it('does not limit the original', () => {
        expect(getQualityProfile(profile, Quality.Original)).toEqual({ ...profile, MaxStreamingBitrate: ORIGINAL_BITRATE });
    });
});

describe('StallMonitor', () => {
    it('reports the second stall within a minute', () => {
        const stalls = new StallMonitor();
        stalls.begin(0);
        expect(stalls.end(1000)).toBe(false);
        stalls.begin(20000);
        expect(stalls.end(21000)).toBe(true);
    });

    it('ignores short stalls and stalls that are far apart', () => {
        const stalls = new StallMonitor();
        stalls.begin(0);
        expect(stalls.end(1000)).toBe(false);
        stalls.begin(5000);
        expect(stalls.end(5200)).toBe(false);
        stalls.begin(90000);
        expect(stalls.end(91000)).toBe(false);
    });

    it('reports a long stall while it lasts, unless it was cancelled', () => {
        const stalls = new StallMonitor();
        stalls.begin(0);
        stalls.begin(3000);
        expect(stalls.isTooLong(5000)).toBe(false);
        expect(stalls.isTooLong(6000)).toBe(true);
        stalls.cancel();
        expect(stalls.isTooLong(9000)).toBe(false);
    });
});
