/**
 * Asks the server for the streams of the gallery, and gets the next video ready before it is shown.
 * @module components/slideshow/galleryStream
 */
import { getMediaInfoApi } from '@jellyfin/sdk/lib/utils/api/media-info-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';
import profileBuilder from 'scripts/browserDeviceProfile';

import { enableHlsJsPlayer } from '../htmlMediaHelper';

import { getQualityProfile, limitFrameRate } from './galleryQuality';

const TICKS_PER_SECOND = 10000000;

/** Videos that stopped this close to the end start from the beginning. */
const END_MARGIN = 2;

/** Enough to play until the server has converted more. */
const PREPARED_PARTS = 2;

/** Gets the position in seconds where a video starts. */
export function getSavedPosition(item) {
    const seconds = (item.UserData?.PlaybackPositionTicks || 0) / TICKS_PER_SECOND;
    return seconds < (item.RunTimeTicks || 0) / TICKS_PER_SECOND - END_MARGIN ? seconds : 0;
}

/** Asks the server how to play a video. */
export async function getSource(item, quality) {
    const apiClient = ServerConnections.getApiClient(item.ServerId);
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
        useHlsJs: source.TranscodingSubProtocol === 'hls' && enableHlsJsPlayer(item.RunTimeTicks, 'Video'),
        url: apiClient.getUrl(limitFrameRate(source.TranscodingUrl, quality))
    };
}

/** Tells the server to stop converting. */
export function stopEncoding(playSessionId, item) {
    if (!playSessionId) return;
    ServerConnections.getApiClient(item.ServerId).stopActiveEncodings(playSessionId).catch(() => { /* It may have ended already */ });
}

/**
 * Reads the parts of a playlist.
 * @param {string} playlist The playlist.
 * @param {string} url Its address.
 * @param {number} time The position in seconds.
 * @param {number} count How many parts are wanted.
 * @returns {string[]} The addresses of the parts from the position on.
 */
export function getPartUrls(playlist, url, time, count) {
    const urls = [];
    let end = 0;
    let length = 0;
    for (const line of playlist.split(/\r?\n/)) {
        if (line.startsWith('#EXTINF:')) {
            length = parseFloat(line.slice(8)) || 0;
        } else if (line && !line.startsWith('#')) {
            end += length;
            if (end > time && urls.length < count) urls.push(new URL(line, url).href);
        }
    }
    return urls;
}

let prepared;

/** Loads the beginning of a converted video, which makes the server convert it. */
async function loadBeginning(source, startTime, files, signal) {
    const load = (url, type) => {
        const file = fetch(url, { signal }).then(response => {
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            return response[type]();
        });
        // Whoever uses the file handles the error, and the other files can still be used
        file.catch(() => { /* handled by the user of the file */ });
        files.set(url, file);
        return file;
    };

    const master = await load(source.url, 'text');
    const path = master.split(/\r?\n/).find(line => line && !line.startsWith('#'));
    if (!path) return;

    const listUrl = new URL(path, source.url).href;
    const parts = getPartUrls(await load(listUrl, 'text'), listUrl, startTime, PREPARED_PARTS);
    for (const url of parts) {
        // One after the other, because the server converts them in this order
        await load(url, 'arrayBuffer');
    }
}

/**
 * Gets a video ready, so that it starts at once.
 * @param {object} item The video. Nothing is prepared without one.
 * @param {string} quality The quality.
 */
export function prepare(item, quality) {
    if (prepared?.item.Id === item?.Id && prepared?.quality === quality) return;
    cancelPreparation();
    if (!item) return;

    /* eslint-disable-next-line compat/compat */
    const abortController = new AbortController();
    const files = new Map();
    const source = getSource(item, quality);
    prepared = { item, quality, source, files, abortController };

    source.then(result => {
        if (result.useHlsJs && !abortController.signal.aborted) {
            return loadBeginning(result, getSavedPosition(item), files, abortController.signal).then(() => {
                // The rest is only converted once someone watches the video
                if (prepared?.files === files) stopEncoding(result.playSessionId, item);
            });
        }
    }).catch(err => {
        if (!abortController.signal.aborted) console.warn('[GalleryVideo] failed to prepare a video', err);
    });
}

/** Forgets the prepared video. */
export function cancelPreparation() {
    if (!prepared) return;

    const { item, source, abortController } = prepared;
    prepared = null;
    abortController.abort();
    source.then(({ playSessionId, useHlsJs }) => {
        if (useHlsJs) stopEncoding(playSessionId, item);
    }).catch(() => { /* There is nothing to stop */ });
}

/**
 * Gets the stream of a video, and the files of it that are already there.
 * @returns {Promise<{source: object, files: Map<string, Promise>}>}
 */
export async function takeSource(item, quality) {
    if (prepared?.item.Id === item.Id && prepared.quality === quality) {
        const { source, files } = prepared;
        prepared = null;
        try {
            return { source: await source, files };
        } catch (err) {
            console.warn('[GalleryVideo] the prepared video can not be used', err);
        }
    } else {
        cancelPreparation();
    }
    return { source: await getSource(item, quality), files: new Map() };
}

/**
 * Creates a loader for hls.js that uses the files that are already there, and loads the others.
 * @param {Function} Loader The normal loader.
 * @param {Map<string, Promise>} files The files.
 */
export function createLoader(Loader, files) {
    return class PreparedLoader extends Loader {
        #isActive = true;

        load(context, config, callbacks) {
            const file = files.get(context.url);
            if (!file) {
                super.load(context, config, callbacks);
                return;
            }

            files.delete(context.url);
            this.context = context;
            const start = performance.now();
            file.then(data => {
                if (!this.#isActive) return;
                const now = performance.now();
                const size = data.byteLength ?? data.length;
                Object.assign(this.stats, { loaded: size, total: size });
                this.stats.loading = { start, first: now, end: now };
                callbacks.onSuccess({ url: context.url, data, code: 200 }, this.stats, context, null);
            }, () => {
                if (this.#isActive) super.load(context, config, callbacks);
            });
        }

        abort() {
            this.#isActive = false;
            super.abort();
        }

        destroy() {
            this.#isActive = false;
            super.destroy();
        }
    };
}
