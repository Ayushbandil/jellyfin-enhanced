/**
 * Plays the videos of the gallery inside its slides.
 * @module components/slideshow/galleryVideo
 */
import { ServerConnections } from 'lib/jellyfin-apiclient';
import appSettings from 'scripts/settings/appSettings';

import { getSecondsAhead, StartBuffer } from './galleryBuffer';
import { addSpeedSample, isConnectionSlow, measureConnection, recheckSlowConnection, resetConnection } from './galleryConnection';
import { Quality, StallMonitor } from './galleryQuality';
import { cancelPreparation, createLoader, getSavedPosition, leaveBeginning, pausePreparation, prepare, prepareOnce, returnSource, stopEncoding, takeSource } from './galleryStream';

const TICKS_PER_SECOND = 10000000;

/** How often the position is sent to the server. */
const PROGRESS_INTERVAL = 10 * 1000;

/**
 * The next video is prepared once this many seconds of the current one are loaded. That is a little more than what is
 * prepared of a video, so its own conversion is running again before the next one starts.
 */
const COMFORTABLE_BUFFER = 8;
/** With mobile data, the next video is prepared this many seconds before the end. */
const MOBILE_DATA_MARGIN = 10;

/** The Android app shows a stretched play sign instead of an empty poster. */
const EMPTY_POSTER = 'data:image/gif;base64,R0lGODlhAQABAIAAAAAAAP///yH5BAEAAAAALAAAAAABAAEAAAIBRAA7';

/** The longest side of the picture that is shown while a video is opened again. */
const STILL_SIZE = 1280;

const QUALITY_KEY = 'galleryVideoQuality';
/** How long Auto stays at the lower quality. */
const AUTO_LOW_TIME = 10 * 60 * 1000;

/** The first part takes longer, because the server has to start converting. */
const MAX_START_TIME = 15 * 1000;

const AUTO_NEXT_KEY = 'galleryAutoNext';

export function getQuality() {
    const quality = appSettings.get(QUALITY_KEY);
    return Object.values(Quality).includes(quality) ? quality : Quality.Auto;
}

export function setQuality(quality) {
    appSettings.set(QUALITY_KEY, quality);
    // Choosing Auto again gives the higher quality another chance
    autoLowUntil = 0;
    resetConnection();
}

let autoLowUntil = 0;

/** Gets the quality that is used now, which is never Auto. */
export function getActiveQuality() {
    const quality = getQuality();
    if (quality !== Quality.Auto) return quality;
    return Date.now() < autoLowUntil || isConnectionSlow() ? Quality.P720F30 : Quality.P1080F60;
}

/** Finds out what Auto has to use. */
async function waitForQuality() {
    if (getQuality() === Quality.Auto) await measureConnection();
}

export function isAutoNextEnabled() {
    return appSettings.get(AUTO_NEXT_KEY) !== 'false';
}

export function setAutoNextEnabled(enabled) {
    appSettings.set(AUTO_NEXT_KEY, enabled.toString());
}

let sharedElement;

/**
 * Gets the only video element of the gallery.
 * The Android app allows playback with sound only on an element that was loaded or played during a tap,
 * so the same element has to be used for every video.
 */
function getElement() {
    if (!sharedElement) {
        sharedElement = document.createElement('video');
        sharedElement.className = 'galleryVideo';
        sharedElement.playsInline = true;
        sharedElement.setAttribute('webkit-playsinline', '');
        sharedElement.preload = 'auto';
        sharedElement.disableRemotePlayback = true;
        sharedElement.poster = EMPTY_POSTER;
    }
    return sharedElement;
}

/** Call this while a tap is handled, so that videos can start later on without another tap. */
export function allowPlayback() {
    const element = getElement();
    if (!element.src) element.load();
    waitForQuality();
}

/** Whether the connection may cost money for every byte. */
function isDataLimited() {
    const { connection } = navigator;
    return !!connection && (connection.saveData || connection.type === 'cellular');
}

/** Starts loading a video before the gallery is open. */
export function prepareVideo(item) {
    prepareOnce([ item ], waitForQuality(), getActiveQuality);
}

/** Checks if the item can be opened by a player outside of Jellyfin, which only the Android app offers. */
export function canOpenInExternalPlayer() {
    return typeof window.ExternalPlayer?.initPlayer === 'function';
}

export default class GalleryVideo {
    /**
     * @param {object} callbacks
     * @param {Function} callbacks.onChange Called when the state changes.
     * @param {Function} callbacks.onEnded Called when a video played to its end.
     */
    constructor({ onChange, onEnded }) {
        this.element = getElement();
        this.onChange = onChange;
        this.onEnded = onEnded;
        this.item = null;
        this.loading = false;
        this.failed = false;
        this.isHeld = false;
        // Counts the requests, so that late answers for an earlier video are ignored
        this.request = 0;
        this.stalls = new StallMonitor();
        this.startBuffer = new StartBuffer(this.element, () => {
            this.loading = this.element.readyState < HTMLMediaElement.HAVE_FUTURE_DATA;
            this.onChange();
        });

        this.listeners = {
            playing: () => {
                this.loading = this.startBuffer.isHolding;
                this.started = true;
                this.#showPicture();
                this.#reportStart();
                if (this.stalls.end(performance.now())) this.#lowerQuality();
                this.onChange();
            },
            waiting: () => {
                this.loading = true;
                if (this.started && !this.element.seeking && !this.element.ended) this.stalls.begin(performance.now());
                this.onChange();
            },
            canplay: () => {
                this.loading = this.startBuffer.isHolding;
                this.onChange();
            },
            seeking: () => {
                this.stalls.cancel();
                if (this.started && this.hls) this.startBuffer.begin();
                // hls.js finishes the part of an earlier position first when the new one is before it
                if (this.started && this.hls && !getSecondsAhead(this.element)) {
                    this.hls.stopLoad();
                    this.hls.startLoad(this.element.currentTime);
                }
                if (this.preparation) leaveBeginning(this.preparation, this.element.currentTime);
            },
            pause: () => {
                this.stalls.cancel();
                this.#reportProgress();
                this.onChange();
            },
            play: () => this.onChange(),
            seeked: () => this.onChange(),
            timeupdate: () => this.onChange(),
            error: () => {
                if (this.item && this.element.getAttribute('src')) this.#fail();
            },
            ended: () => {
                const { item } = this;
                this.#reportStop(true);
                this.onChange();
                if (item) this.onEnded();
            }
        };
        for (const [ name, listener ] of Object.entries(this.listeners)) {
            this.element.addEventListener(name, listener);
        }
    }

    get duration() {
        return (this.item?.RunTimeTicks || 0) / TICKS_PER_SECOND || this.element.duration || 0;
    }

    get currentTime() {
        // The position is not known before the video is loaded
        return this.element.readyState > 0 ? this.element.currentTime : this.startTime || 0;
    }

    get paused() {
        return this.element.paused;
    }

    /**
     * Shows a video and starts it.
     * @param {object} item The video.
     * @param {HTMLElement} container The slide that shows it.
     * @param {number} [startTime] The position in seconds.
     */
    async open(item, container, startTime) {
        this.close();

        const { still } = this;
        this.still = null;
        this.item = item;
        this.loading = true;
        this.failed = false;
        this.quality = null;
        this.suspended = false;
        this.startTime = startTime ?? getSavedPosition(item);
        this.started = false;
        this.stalls.reset();
        const request = ++this.request;
        this.openedAt = performance.now();
        this.watchTimer = setInterval(() => this.#checkSpeed(), 1000);

        if (still) container.appendChild(still);
        container.appendChild(this.element);
        this.shownStill = still;
        this.onChange();

        try {
            await waitForQuality();
            if (request !== this.request) return;

            this.quality = getActiveQuality();
            const preparation = await takeSource(item, this.quality);
            const source = await preparation.source;
            if (request !== this.request) {
                stopEncoding(source.playSessionId, item);
                return;
            }

            this.source = source;
            this.preparation = preparation;
            if (source.useHlsJs) {
                await this.#attachHls(source.url, preparation.files, request);
                if (request !== this.request) return;
            } else {
                this.element.src = source.url;
                if (this.startTime) this.element.currentTime = this.startTime;
            }
            await this.play();
        } catch (err) {
            if (request !== this.request) return;
            console.error('[GalleryVideo] failed to open the video', err);
            this.#fail();
        }
    }

    async play() {
        if (this.isHeld) {
            this.loading = false;
            this.onChange();
            return;
        }

        try {
            await this.element.play();
        } catch (err) {
            // The browser wants a tap first, or something else was opened in the meantime
            if (err.name !== 'NotAllowedError' && err.name !== 'AbortError') throw err;
            this.loading = false;
            this.onChange();
        }
    }

    pause() {
        this.element.pause();
    }

    /**
     * Pauses the video while a window covers it, also when it is still loading.
     * @returns {Function} Ends the pause. Called with true, a video that was playing goes on.
     */
    hold() {
        const { item } = this;
        const wasPlaying = !this.element.paused || (this.loading && !this.started);
        this.isHeld = true;
        this.pause();

        return shouldResume => {
            this.isHeld = false;
            if (!shouldResume || !wasPlaying || !item || this.item !== item) return;
            if (this.failed || this.suspended || !this.element.paused) return;
            this.play().catch(() => this.#fail());
        };
    }

    togglePlay() {
        if (this.failed || this.suspended) {
            this.retry();
        } else if (this.element.paused) {
            this.play().catch(() => this.#fail());
        } else {
            this.pause();
        }
    }

    seek(seconds) {
        if (this.element.readyState > 0) {
            this.element.currentTime = seconds;
        } else {
            this.startTime = seconds;
        }
        this.onChange();
    }

    /** Opens the current video again at the same position, for example with another quality. */
    retry() {
        if (this.item && this.element.parentNode) {
            this.still = this.#takeStill();
            return this.open(this.item, this.element.parentNode, this.currentTime);
        }
    }

    /** Stops the current video. */
    close() {
        this.request++;
        if (!this.item) return;

        this.#remember();
        if (this.preparation) returnSource(this.preparation, this.failed ? Infinity : getSavedPosition(this.item));
        this.#unload();
        this.item = null;
        this.element.remove();
        this.shownStill?.remove();
        this.shownStill = null;
    }

    /**
     * Gets other videos ready while the current one plays well, or while a photo is shown.
     * @param {object[]} items The videos, the most important first.
     * @param {boolean} isNeeded Whether the first one follows by itself.
     */
    prepareNext(items, isNeeded) {
        if (this.item && !this.#hasTimeForNext(isNeeded)) {
            if (this.started && this.loading) pausePreparation();
            return;
        }
        if (!this.item && isDataLimited()) return;
        if (!isDataLimited()) recheckSlowConnection();
        prepare(isDataLimited() ? items.slice(0, 1) : items, getActiveQuality());
    }

    #hasTimeForNext(isNeeded) {
        const { element, duration } = this;
        if (!this.started || this.loading || this.failed || element.seeking) return false;
        if (isDataLimited() && !(isNeeded && duration - element.currentTime < MOBILE_DATA_MARGIN)) return false;

        const { buffered, currentTime } = element;
        for (let i = 0; i < buffered.length; i++) {
            if (buffered.start(i) <= currentTime && buffered.end(i) >= Math.min(currentTime + COMFORTABLE_BUFFER, duration - 1)) return true;
        }
        return false;
    }

    /** Shows the video instead of the still picture, once it has a picture of its own. */
    #showPicture() {
        const { request } = this;
        const show = () => {
            if (request !== this.request) return;
            this.element.classList.add('galleryVideo-ready');
            this.shownStill?.remove();
            this.shownStill = null;
        };
        if (this.element.requestVideoFrameCallback) this.element.requestVideoFrameCallback(show);
        else show();
    }

    /** Keeps the current picture for the time until the video is open again. */
    #takeStill() {
        const { videoWidth, videoHeight } = this.element;
        if (this.shownStill) return this.shownStill;
        if (!videoWidth || this.element.readyState < 2) return null;

        const scale = Math.min(1, STILL_SIZE / Math.max(videoWidth, videoHeight));
        const still = document.createElement('canvas');
        still.className = 'galleryVideoStill';
        still.width = Math.round(videoWidth * scale);
        still.height = Math.round(videoHeight * scale);
        still.getContext('2d').drawImage(this.element, 0, 0, still.width, still.height);
        return still;
    }

    /** Stops loading the video while another player shows it. It opens again at the same position. */
    suspend() {
        this.request++;
        if (!this.item) return;

        const { currentTime } = this;
        const still = this.#takeStill();
        if (still) this.element.before(still);
        this.shownStill = still;
        this.#unload();
        this.startTime = currentTime;
        this.suspended = true;
        this.loading = false;
        this.onChange();
    }

    #unload() {
        clearInterval(this.watchTimer);
        this.#reportStop();
        stopEncoding(this.source?.playSessionId, this.item);
        this.source = null;
        this.preparation = null;

        this.hls?.destroy();
        this.hls = null;
        this.startBuffer.reset();
        this.element.classList.remove('galleryVideo-ready');
        this.element.pause();
        this.element.removeAttribute('src');
        this.element.load();
    }

    destroy() {
        this.close();
        cancelPreparation();
        for (const [ name, listener ] of Object.entries(this.listeners)) {
            this.element.removeEventListener(name, listener);
        }
    }

    /** Notices a video that does not get going, or that stopped for too long. */
    #checkSpeed() {
        const now = performance.now();
        const isStartTooLong = !this.started && this.loading && now - this.openedAt >= MAX_START_TIME;
        if (isStartTooLong || this.stalls.isTooLong(now)) this.#lowerQuality();
        // The beginning is not needed any more
        if (this.preparation?.endTime < this.currentTime) this.preparation.files.clear();
    }

    /** Continues with less data, if the quality was not chosen. */
    #lowerQuality() {
        this.stalls.reset();
        if (getQuality() !== Quality.Auto || this.quality === Quality.P720F30) return;

        autoLowUntil = Date.now() + AUTO_LOW_TIME;
        this.retry();
    }

    /** Keeps the position on the item, so that swiping back continues there. */
    #remember() {
        const position = this.element.ended ? 0 : Math.max(this.currentTime, 0);
        this.item.UserData = {
            ...this.item.UserData,
            PlaybackPositionTicks: Math.round(position * TICKS_PER_SECOND)
        };
    }

    #fail() {
        this.failed = true;
        this.loading = false;
        this.onChange();
    }

    async #attachHls(url, files, request) {
        const { default: Hls } = await import('hls.js/dist/hls.js');
        if (request !== this.request) return;

        const hls = new Hls({
            startPosition: this.startTime || 0,
            loader: createLoader(Hls.DefaultConfig.loader, files),
            // The server may need a moment to convert the first part
            manifestLoadingTimeOut: 20000,
            lowLatencyMode: false,
            // The worker fails in production builds, and hls.js then loads everything again
            enableWorker: false,
            maxBufferLength: 30,
            maxMaxBufferLength: 30,
            backBufferLength: 60
        });
        this.hls = hls;

        this.startBuffer.begin();
        hls.on(Hls.Events.FRAG_LOADED, (_event, { frag }) => {
            const { loading: { first, end }, total } = frag.stats;
            // The speed of prepared parts was remembered when they were loaded
            if (!files.has(frag.url)) addSpeedSample(total, end - first);
            this.startBuffer.onPart(end - first, frag.duration);
        });
        hls.on(Hls.Events.FRAG_BUFFERED, () => this.startBuffer.onProgress());

        let recovered = false;
        hls.on(Hls.Events.ERROR, (_event, error) => {
            if (!error.fatal || this.hls !== hls) return;
            if (error.type === Hls.ErrorTypes.MEDIA_ERROR && !recovered) {
                recovered = true;
                hls.recoverMediaError();
            } else {
                console.error('[GalleryVideo] the stream failed', error.type, error.details);
                this.#fail();
            }
        });
        hls.loadSource(url);
        hls.attachMedia(this.element);
    }

    #getReport() {
        return {
            ItemId: this.item.Id,
            MediaSourceId: this.source.mediaSourceId,
            PlaySessionId: this.source.playSessionId,
            PlayMethod: this.source.playMethod,
            PositionTicks: Math.round(Math.max(this.currentTime, 0) * TICKS_PER_SECOND),
            IsPaused: this.element.paused,
            CanSeek: true
        };
    }

    #send(method, body) {
        ServerConnections.getApiClient(this.item.ServerId)[method](body).catch(err => {
            console.warn('[GalleryVideo] failed to report the playback', err);
        });
    }

    #reportStart() {
        if (this.reporting || !this.source) return;
        this.reporting = true;
        this.#send('reportPlaybackStart', this.#getReport());
        this.progressTimer = setInterval(() => this.#reportProgress(), PROGRESS_INTERVAL);
    }

    #reportProgress() {
        if (!this.reporting) return;
        this.#send('reportPlaybackProgress', this.#getReport());
    }

    #reportStop(ended = false) {
        clearInterval(this.progressTimer);
        if (!this.reporting) return;
        this.reporting = false;

        const report = this.#getReport();
        if (ended) report.PositionTicks = this.item.RunTimeTicks || report.PositionTicks;
        this.#send('reportPlaybackStopped', report);
    }
}
