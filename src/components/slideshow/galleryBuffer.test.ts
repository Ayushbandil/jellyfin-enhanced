import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';

import { getSecondsAhead, StartBuffer } from './galleryBuffer';

function createVideo(currentTime = 0, duration = 60) {
    const ranges: number[][] = [];
    return {
        ranges,
        currentTime,
        duration,
        playbackRate: 1,
        buffered: {
            get length() {
                return ranges.length;
            },
            start: (i: number) => ranges[i][0],
            end: (i: number) => ranges[i][1]
        }
    };
}

describe('getSecondsAhead', () => {
    it('counts only what follows the position without a gap', () => {
        const video = createVideo(10);
        expect(getSecondsAhead(video)).toBe(0);
        video.ranges.push([ 0, 5 ], [ 10.02, 12 ], [ 20, 30 ]);
        expect(getSecondsAhead(video)).toBe(2);
    });
});

describe('StartBuffer', () => {
    beforeEach(() => {
        vi.useFakeTimers();
    });
    afterEach(() => {
        vi.useRealTimers();
    });

    const open = (video: ReturnType<typeof createVideo>) => {
        const onRelease = vi.fn();
        const buffer = new StartBuffer(video as unknown as HTMLVideoElement, onRelease);
        buffer.begin();
        return { buffer, onRelease };
    };

    it('starts at once on a fast connection', () => {
        const video = createVideo();
        const { buffer } = open(video);
        buffer.onPart(50, 1);
        expect(video.playbackRate).toBe(1);
        // Only the first part decides
        buffer.onPart(900, 1);
        expect(buffer.isHolding).toBe(false);
    });

    it('waits for three seconds on a slow connection', () => {
        const video = createVideo();
        const { buffer, onRelease } = open(video);
        buffer.onPart(450, 1);
        expect(video.playbackRate).toBe(0);
        video.ranges.push([ 0, 2 ]);
        buffer.onProgress();
        expect(buffer.isHolding).toBe(true);
        video.ranges[0][1] = 3;
        buffer.onProgress();
        expect(video.playbackRate).toBe(1);
        expect(onRelease).toHaveBeenCalledOnce();
    });

    it('does not wait for more than the video has', () => {
        const video = createVideo(58);
        video.ranges.push([ 58, 59.8 ]);
        const { buffer } = open(video);
        buffer.onPart(450, 1);
        expect(buffer.isHolding).toBe(false);
    });

    it('does not wait forever, and not after it was reset', () => {
        const video = createVideo();
        const { buffer, onRelease } = open(video);
        buffer.onPart(450, 1);
        vi.advanceTimersByTime(5000);
        expect(video.playbackRate).toBe(1);
        expect(onRelease).toHaveBeenCalledOnce();

        buffer.begin();
        buffer.onPart(450, 1);
        buffer.reset();
        vi.advanceTimersByTime(5000);
        expect(video.playbackRate).toBe(1);
        expect(onRelease).toHaveBeenCalledOnce();
    });
});
