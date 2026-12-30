/**
 * The qualities of the videos in the gallery.
 * @module components/slideshow/galleryQuality
 */

export const Quality = {
    /** Takes 1080p at 60 fps, or 720p if the connection is slow or the video keeps stopping. */
    Auto: 'auto',
    P1080F60: '1080p60',
    P1080F30: '1080p30',
    P720F30: '720p30',
    /** The file as it is, as long as the browser supports its format. */
    Original: 'original'
};

export const ORIGINAL_BITRATE = 1000000000;

/**
 * The limits of the qualities. The side is the long one, so that upright videos are not made smaller than others.
 * The bitrates are bits per second and include the sound. With less, the server makes the picture smaller:
 * 1080p needs about 9 Mbps at 60 fps and 6 Mbps at 30 fps, and 720p needs 3 Mbps.
 */
const LIMITS = {
    [Quality.P1080F60]: { side: 1920, frameRate: 60, bitrate: 10000000 },
    [Quality.P1080F30]: { side: 1920, frameRate: 30, bitrate: 8000000 },
    [Quality.P720F30]: { side: 1280, frameRate: 30, bitrate: 4000000 }
};

/** Many cameras record slightly more than they say, such as 30.02. These files don't have to be converted. */
const FRAME_RATE_TOLERANCE = 1;

/** Makes the server convert to the exact frame rate instead of the limit. */
export function limitFrameRate(url, quality) {
    const frameRate = LIMITS[quality]?.frameRate;
    if (!frameRate) return url;
    return url.replace(new RegExp(`([?&]MaxFramerate=)${frameRate + FRAME_RATE_TOLERANCE}(?=&|$)`, 'i'), `$1${frameRate}`);
}

/**
 * Limits a device profile to a quality.
 * Files within the limits are still played as they are.
 */
export function getQualityProfile(profile, quality) {
    const limits = LIMITS[quality];
    if (!limits) return { ...profile, MaxStreamingBitrate: ORIGINAL_BITRATE };

    const atMost = (property, value) => ({
        Condition: 'LessThanEqual',
        Property: property,
        Value: value.toString(),
        IsRequired: false
    });

    return {
        ...profile,
        MaxStreamingBitrate: limits.bitrate,
        CodecProfiles: [
            ...profile.CodecProfiles,
            {
                Type: 'Video',
                Conditions: [
                    atMost('Width', limits.side),
                    atMost('Height', limits.side),
                    atMost('VideoFramerate', limits.frameRate + FRAME_RATE_TOLERANCE)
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
                // The server hands out whole parts, so short ones start sooner
                SegmentLength: 1,
                BreakOnNonKeyFrames: false
            }
        ]
    };
}

/** Shorter interruptions are hardly noticed. */
const MIN_STALL = 700;
/** A single interruption this long is enough. */
const LONG_STALL = 6000;
/** This many interruptions within the time below are too many. */
const MAX_STALLS = 2;
const STALL_WINDOW = 60 * 1000;

/** Decides when a video stops too often for its quality. Times are in milliseconds. */
export class StallMonitor {
    #stalls = [];
    #start = null;

    /** The video stopped to load. */
    begin(now) {
        this.#start ??= now;
    }

    /** Checks a video that still loads. */
    isTooLong(now) {
        return this.#start !== null && now - this.#start >= LONG_STALL;
    }

    /**
     * The video plays again.
     * @returns {boolean} Whether a lower quality is needed.
     */
    end(now) {
        if (this.#start === null) return false;
        const duration = now - this.#start;
        this.#start = null;
        if (duration < MIN_STALL) return false;

        this.#stalls = [ ...this.#stalls.filter(time => now - time < STALL_WINDOW), now ];
        return this.#stalls.length >= MAX_STALLS;
    }

    /** Loading that was asked for, such as after jumping to another position, is not a stall. */
    cancel() {
        this.#start = null;
    }

    reset() {
        this.#stalls = [];
        this.#start = null;
    }
}
