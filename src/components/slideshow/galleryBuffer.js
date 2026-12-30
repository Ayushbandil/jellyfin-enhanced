/**
 * Lets a video start as soon as it has a picture on a fast connection, and with a few seconds in reserve on a slow one.
 * The parts are short, so a slow connection would otherwise stop the video after each of the first ones.
 * @module components/slideshow/galleryBuffer
 */

/** Seconds that are loaded before a video starts on a slow connection. */
const RESERVE = 3;

/** A connection is slow when a part needs more than this share of its own length to be sent. */
const SLOW_SHARE = 0.25;

/** The longest wait for the reserve, in milliseconds. */
const MAX_HOLD = 5000;

/** Gets how many seconds are loaded after the current position. */
export function getSecondsAhead({ buffered, currentTime }) {
    for (let i = 0; i < buffered.length; i++) {
        // The first picture can be a little later than the position
        if (buffered.start(i) <= currentTime + 0.5 && buffered.end(i) > currentTime) return buffered.end(i) - currentTime;
    }
    return 0;
}

export class StartBuffer {
    #element;
    #onRelease;
    #isWaiting = false;
    #timer = null;

    /**
     * @param {HTMLVideoElement} element The video.
     * @param {Function} onRelease Called when a video that was held goes on.
     */
    constructor(element, onRelease) {
        this.#element = element;
        this.#onRelease = onRelease;
    }

    /** Whether the video is held at the moment. */
    get isHolding() {
        return this.#timer !== null;
    }

    /** The video opens or jumps, so the next part decides how it goes on. */
    begin() {
        this.reset();
        this.#isWaiting = true;
    }

    /**
     * A part has arrived, but is not in the video yet.
     * @param {number} sendTime How long it took to send it, without the time to convert it, in milliseconds.
     * @param {number} duration The length of the part in seconds.
     */
    onPart(sendTime, duration) {
        if (!this.#isWaiting) return;
        this.#isWaiting = false;
        if (sendTime / 1000 < duration * SLOW_SHARE || this.#isEnough()) return;

        // Not paused, because the video has to go on without another tap
        this.#element.playbackRate = 0;
        this.#timer = setTimeout(() => this.#release(), MAX_HOLD);
    }

    /** More of the video is loaded. */
    onProgress() {
        if (this.isHolding && this.#isEnough()) this.#release();
    }

    reset() {
        clearTimeout(this.#timer);
        this.#timer = null;
        this.#isWaiting = false;
        this.#element.playbackRate = 1;
    }

    #isEnough() {
        const { duration, currentTime } = this.#element;
        // The last part can end a little earlier than the video
        const rest = duration > 0 ? duration - currentTime - 0.5 : Infinity;
        return getSecondsAhead(this.#element) >= Math.min(RESERVE - 0.1, rest);
    }

    #release() {
        this.reset();
        this.#onRelease();
    }
}
