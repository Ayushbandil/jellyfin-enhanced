import { describe, expect, it } from 'vitest';

import { getSmoothProfile, limitFrameRate, SMOOTH_BITRATE } from './galleryQuality';

describe('limitFrameRate', () => {
    it('replaces the limit with the exact frame rate', () => {
        expect(limitFrameRate('/a?MaxFramerate=61&b=1')).toBe('/a?MaxFramerate=60&b=1');
        expect(limitFrameRate('/a?b=1&MaxFramerate=61')).toBe('/a?b=1&MaxFramerate=60');
    });

    it('keeps other frame rates', () => {
        expect(limitFrameRate('/a?MaxFramerate=29.97&b=61')).toBe('/a?MaxFramerate=29.97&b=61');
        expect(limitFrameRate('/a?MaxFramerate=61.5')).toBe('/a?MaxFramerate=61.5');
    });
});

describe('getSmoothProfile', () => {
    const profile = { CodecProfiles: [{ Type: 'Audio' }], TranscodingProfiles: [], DirectPlayProfiles: [{ Type: 'Video' }] };

    it('adds the limits and keeps what the browser can play', () => {
        const smooth = getSmoothProfile(profile);
        expect(smooth.MaxStreamingBitrate).toBe(SMOOTH_BITRATE);
        expect(smooth.DirectPlayProfiles).toEqual(profile.DirectPlayProfiles);
        expect(smooth.CodecProfiles).toHaveLength(2);
        expect(smooth.TranscodingProfiles).toHaveLength(1);
    });

    it('does not change the given profile', () => {
        getSmoothProfile(profile);
        expect(profile.CodecProfiles).toHaveLength(1);
    });
});
