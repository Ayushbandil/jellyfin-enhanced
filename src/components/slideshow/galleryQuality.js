/**
 * The qualities of the videos in the gallery.
 * @module components/slideshow/galleryQuality
 */

export const Quality = {
    /** At most 1080p, a normal frame rate and a bitrate that phones and home connections can keep up with. */
    Smooth: 'smooth',
    /** The file as it is, as long as the browser supports its format. */
    Original: 'original'
};

/** Bits per second, including the sound. Below about 9 Mbps, the server reduces 60 fps videos to 720p. */
export const SMOOTH_BITRATE = 10000000;
export const ORIGINAL_BITRATE = 1000000000;

/** The long side, so that upright videos are not made smaller than others. */
const SMOOTH_MAX_SIDE = 1920;
export const SMOOTH_FRAME_RATE = 60;

/** Many cameras record slightly more than they say, such as 60.02. These files don't have to be converted. */
const FRAME_RATE_LIMIT = SMOOTH_FRAME_RATE + 1;

/** Makes the server convert to the exact frame rate instead of the limit. */
export function limitFrameRate(url) {
    return url.replace(new RegExp(`([?&]MaxFramerate=)${FRAME_RATE_LIMIT}(?=&|$)`, 'i'), `$1${SMOOTH_FRAME_RATE}`);
}

/**
 * Limits a device profile to what plays without interruptions.
 * Files within the limits are still played as they are.
 */
export function getSmoothProfile(profile) {
    const atMost = (property, value) => ({
        Condition: 'LessThanEqual',
        Property: property,
        Value: value.toString(),
        IsRequired: false
    });

    return {
        ...profile,
        MaxStreamingBitrate: SMOOTH_BITRATE,
        CodecProfiles: [
            ...profile.CodecProfiles,
            {
                Type: 'Video',
                Conditions: [
                    atMost('Width', SMOOTH_MAX_SIDE),
                    atMost('Height', SMOOTH_MAX_SIDE),
                    atMost('VideoFramerate', FRAME_RATE_LIMIT)
                ]
            }
        ],
        // The fastest format to convert to, which every browser plays
        TranscodingProfiles: [
            {
                Container: 'ts',
                Type: 'Video',
                AudioCodec: 'aac',
                VideoCodec: 'h264',
                Context: 'Streaming',
                Protocol: 'hls',
                MaxAudioChannels: '2',
                MinSegments: '1',
                BreakOnNonKeyFrames: false
            }
        ]
    };
}
