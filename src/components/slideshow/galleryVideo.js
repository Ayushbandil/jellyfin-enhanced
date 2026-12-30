/**
 * Plays the videos of the gallery inside its slides.
 * @module components/slideshow/galleryVideo
 */
import { getMediaInfoApi } from '@jellyfin/sdk/lib/utils/api/media-info-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';
import profileBuilder from 'scripts/browserDeviceProfile';
import appSettings from 'scripts/settings/appSettings';

import { enableHlsJsPlayer } from '../htmlMediaHelper';

import { getQualityProfile, limitFrameRate, Quality, StallMonitor } from './galleryQuality';

const TICKS_PER_SECOND = 10000000;

/** How often the position is sent to the server. */
const PROGRESS_INTERVAL = 10 * 1000;

/** Videos that stopped this close to the end start from the beginning. */
const END_MARGIN = 2;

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
}

let autoLowUntil = 0;

/** Gets the quality that is used now, which is never Auto. */
export function getActiveQuality() {
    const quality = getQuality();
    if (quality !== Quality.Auto) return quality;
    return Date.now() < autoLowUntil ? Quality.P720F30 : Quality.P1080F60;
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
    }
    return sharedElement;
}

/** Call this while a tap is handled, so that videos can start later on without another tap. */
export function allowPlayback() {
    const element = getElement();
    if (!element.src) element.load();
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
        // Counts the requests, so that late answers for an earlier video are ignored
        this.request = 0;
        this.stalls = new StallMonitor();

        this.listeners = {
            playing: () => {
                this.loading = false;
                this.started = true;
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
                this.loading = false;
                this.onChange();
            },
            seeking: () => this.stalls.cancel(),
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

        this.item = item;
        this.loading = true;
        this.failed = false;
        this.suspended = false;
        this.startTime = startTime ?? this.#getSavedPosition(item);
        this.started = false;
        this.stalls.reset();
        const request = ++this.request;
        this.openedAt = performance.now();
        this.watchTimer = setInterval(() => this.#checkSpeed(), 1000);

        container.appendChild(this.element);
        this.onChange();

        try {
            const source = await this.#getSource(item);
            if (request !== this.request) {
                this.#stopEncoding(source.playSessionId, item);
                return;
            }

            this.source = source;
            if (source.isHls && enableHlsJsPlayer(item.RunTimeTicks, 'Video')) {
                await this.#attachHls(source.url, request);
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
            return this.open(this.item, this.element.parentNode, this.currentTime);
        }
    }

    /** Stops the current video. */
    close() {
        this.request++;
        if (!this.item) return;

        this.#remember();
        this.#unload();
        this.item = null;
        this.element.remove();
    }

    /** Stops loading the video while another player shows it. It opens again at the same position. */
    suspend() {
        this.request++;
        if (!this.item) return;

        const { currentTime } = this;
        this.#unload();
        this.startTime = currentTime;
        this.suspended = true;
        this.loading = false;
        this.onChange();
    }

    #unload() {
        clearInterval(this.watchTimer);
        this.#reportStop();
        this.#stopEncoding(this.source?.playSessionId, this.item);
        this.source = null;

        this.hls?.destroy();
        this.hls = null;
        this.element.pause();
        this.element.removeAttribute('src');
        this.element.load();
    }

    destroy() {
        this.close();
        for (const [ name, listener ] of Object.entries(this.listeners)) {
            this.element.removeEventListener(name, listener);
        }
    }

    /** Notices a video that does not get going, or that stopped for too long. */
    #checkSpeed() {
        const now = performance.now();
        const isStartTooLong = !this.started && this.loading && now - this.openedAt >= MAX_START_TIME;
        if (isStartTooLong || this.stalls.isTooLong(now)) this.#lowerQuality();
    }

    /** Continues with less data, if the quality was not chosen. */
    #lowerQuality() {
        this.stalls.reset();
        if (getQuality() !== Quality.Auto || getActiveQuality() === Quality.P720F30) return;

        autoLowUntil = Date.now() + AUTO_LOW_TIME;
        this.retry();
    }

    #getSavedPosition(item) {
        const seconds = (item.UserData?.PlaybackPositionTicks || 0) / TICKS_PER_SECOND;
        return seconds < this.duration - END_MARGIN ? seconds : 0;
    }

    /** Keeps the position on the item, so that swiping back continues there. */
    #remember() {
        const position = this.element.ended ? 0 : this.currentTime;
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

    /** Asks the server how to play the video. */
    async #getSource(item) {
        const apiClient = ServerConnections.getApiClient(item.ServerId);
        const quality = getActiveQuality();
        const profile = getQualityProfile(profileBuilder({}), quality);

        const { data } = await getMediaInfoApi(ServerConnections.getApi(item.ServerId)).getPostedPlaybackInfo({
            itemId: item.Id,
            userId: apiClient.getCurrentUserId(),
            playbackInfoDto: {
                UserId: apiClient.getCurrentUserId(),
                MaxStreamingBitrate: profile.MaxStreamingBitrate,
                AutoOpenLiveStream: true,
                // Subtitles are not shown in the gallery
                SubtitleStreamIndex: -1,
                DeviceProfile: profile
            }
        });

        const source = data.MediaSources?.[0];
        if (!source) throw new Error(data.ErrorCode || 'No media source');

        const result = { playSessionId: data.PlaySessionId, mediaSourceId: source.Id };
        if (source.SupportsDirectPlay || source.SupportsDirectStream) {
            return {
                ...result,
                playMethod: source.SupportsDirectPlay ? 'DirectPlay' : 'DirectStream',
                url: apiClient.getUrl(`Videos/${item.Id}/stream.${source.Container.split(',')[0]}`, {
                    Static: true,
                    mediaSourceId: source.Id,
                    deviceId: apiClient.deviceId(),
                    ApiKey: apiClient.accessToken(),
                    ...(source.ETag && { Tag: source.ETag })
                })
            };
        }
        if (!source.TranscodingUrl) throw new Error('The video can not be converted');

        return {
            ...result,
            playMethod: 'Transcode',
            isHls: source.TranscodingSubProtocol === 'hls',
            url: apiClient.getUrl(limitFrameRate(source.TranscodingUrl, quality))
        };
    }

    async #attachHls(url, request) {
        const { default: Hls } = await import('hls.js/dist/hls.js');
        if (request !== this.request) return;

        const hls = new Hls({
            startPosition: this.startTime || 0,
            // The server may need a moment to convert the first part
            manifestLoadingTimeOut: 20000,
            lowLatencyMode: false,
            maxBufferLength: 30,
            maxMaxBufferLength: 30,
            backBufferLength: 60
        });
        this.hls = hls;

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
            PositionTicks: Math.round(this.currentTime * TICKS_PER_SECOND),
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

    /** Tells the server to stop converting. */
    #stopEncoding(playSessionId, item) {
        if (!playSessionId) return;
        const apiClient = ServerConnections.getApiClient(item.ServerId);
        apiClient.stopActiveEncodings(playSessionId).catch(() => { /* It may have ended already */ });
    }
}
