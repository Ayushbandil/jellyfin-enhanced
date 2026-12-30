/**
 * Asks the server for the streams of the gallery, and gets the next video ready before it is shown.
 * @module components/slideshow/galleryStream
 */
import { getMediaInfoApi } from '@jellyfin/sdk/lib/utils/api/media-info-api';

import { ServerConnections } from 'lib/jellyfin-apiclient';
import profileBuilder from 'scripts/browserDeviceProfile';

import { enableHlsJsPlayer } from '../htmlMediaHelper';

import { addSpeedSample } from './galleryConnection';
import { getQualityProfile, limitFrameRate } from './galleryQuality';

const TICKS_PER_SECOND = 10000000;

/** Videos that stopped this close to the end start from the beginning. */
const END_MARGIN = 2;

/** This many seconds are enough to play until the server has converted more. */
const PREPARED_SECONDS = 6;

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
 * @param {number} from The position in seconds.
 * @param {number} to The end of what is wanted, in seconds.
 * @returns {{urls: string[], end: number}} The addresses of the parts between the positions, and where they end.
 */
export function getParts(playlist, url, from, to) {
    const urls = [];
    let position = 0;
    let length = 0;
    for (const line of playlist.split(/\r?\n/)) {
        if (line.startsWith('#EXTINF:')) {
            length = parseFloat(line.slice(8)) || 0;
        } else if (line && !line.startsWith('#')) {
            if (position >= to) break;
            position += length;
            if (position > from) urls.push(new URL(line, url).href);
        }
    }
    return { urls, end: position };
}

/** Loads the beginning of a converted video, which makes the server convert it. */
async function loadBeginning(url, preparation) {
    const { files, startTime, abortController: { signal } } = preparation;
    const load = (address, type) => {
        const file = fetch(address, { signal }).then(async response => {
            if (!response.ok) throw new Error(`HTTP ${response.status}`);
            const start = performance.now();
            const data = await response[type]();
            file.sendTime = performance.now() - start;
            if (type === 'arrayBuffer') addSpeedSample(data.byteLength, file.sendTime);
            return data;
        });
        // Whoever uses the file handles the error, and the other files can still be used
        file.catch(() => { /* handled by the user of the file */ });
        files.set(address, file);
        return file;
    };

    const master = await load(url, 'text');
    const path = master.split(/\r?\n/).find(line => line && !line.startsWith('#'));
    if (!path) return;

    const listUrl = new URL(path, url).href;
    const { urls, end } = getParts(await load(listUrl, 'text'), listUrl, startTime, startTime + PREPARED_SECONDS);
    for (const partUrl of urls) {
        // One after the other, because the server converts them in this order
        await load(partUrl, 'arrayBuffer');
    }
    preparation.endTime = end;
}

/** The videos that are ready or get ready, by the id of the item. */
const preparations = new Map();
/** What to get ready, the most important first. */
let wanted = { items: [], quality: null };

function startPreparation(item, quality) {
    const preparation = {
        item,
        quality,
        startTime: getSavedPosition(item),
        source: getSource(item, quality),
        files: new Map(),
        /* eslint-disable-next-line compat/compat */
        abortController: new AbortController(),
        isReady: false
    };
    const { signal } = preparation.abortController;
    preparations.set(item.Id, preparation);

    preparation.source.then(async source => {
        if (!source.useHlsJs || signal.aborted) return;
        try {
            await loadBeginning(source.url, preparation);
        } finally {
            // The rest is only converted once someone watches the video
            if (preparations.get(item.Id) === preparation) stopEncoding(source.playSessionId, item);
        }
    }).catch(err => {
        if (!signal.aborted) console.warn('[GalleryVideo] failed to prepare a video', err);
    }).finally(() => {
        preparation.isReady = true;
        prepareWanted();
    });
}

/** Prepares one video at a time, so that the server still has enough time for the one that plays. */
function prepareWanted() {
    if ([ ...preparations.values() ].some(({ isReady }) => !isReady)) return;
    const item = wanted.items.find(({ Id }) => !preparations.has(Id));
    if (item) startPreparation(item, wanted.quality);
}

function forget(preparation) {
    const { item, source, abortController, isReady } = preparation;
    preparations.delete(item.Id);
    if (isReady) return;
    abortController.abort();
    source.then(({ playSessionId, useHlsJs }) => {
        if (useHlsJs) stopEncoding(playSessionId, item);
    }).catch(() => { /* There is nothing to stop */ });
}

/**
 * Gets videos ready, so that they start at once. All others are forgotten.
 * @param {object[]} items The videos, the most important first.
 * @param {string} quality The quality.
 */
export function prepare(items, quality) {
    wanted = { items, quality };
    for (const preparation of preparations.values()) {
        if (preparation.quality !== quality || !items.some(({ Id }) => Id === preparation.item.Id)) forget(preparation);
    }
    prepareWanted();
}

/**
 * Gets videos ready once the quality is known, unless something else is wanted by then.
 * @param {object[]} items The videos, the most important first.
 * @param {Promise} known Resolves when the quality is known.
 * @param {Function} getQuality Gets the quality.
 */
export async function prepareOnce(items, known, getQuality) {
    const waiting = { items: [], quality: null };
    wanted = waiting;
    await known;
    if (wanted === waiting) prepare(items, getQuality());
}

/** Leaves the server to the video that plays. What is ready stays. */
export function pausePreparation() {
    wanted = { items: [], quality: null };
    for (const preparation of preparations.values()) {
        if (!preparation.isReady) forget(preparation);
    }
}

/** Forgets all prepared videos. */
export function cancelPreparation() {
    pausePreparation();
    preparations.clear();
}

/**
 * Gets the stream of a video, and the files of it that are already there.
 * @returns {Promise<{source: object, files: Map<string, Promise>, startTime?: number, endTime?: number}>}
 */
export async function takeSource(item, quality) {
    const preparation = preparations.get(item.Id);
    const isUsable = preparation?.quality === quality;
    if (isUsable) preparations.delete(item.Id);
    pausePreparation();

    if (isUsable) {
        try {
            await preparation.source;
            return preparation;
        } catch (err) {
            console.warn('[GalleryVideo] the prepared video can not be used', err);
        }
    }
    return { source: getSource(item, quality), files: new Map() };
}

/**
 * Stops loading the beginning of a video when someone jumps away from it. The server converts one place of a video
 * at a time, so it would keep going back to the beginning.
 * @param {object} preparation What takeSource returned.
 * @param {number} time The position in seconds that someone jumped to.
 */
export function leaveBeginning({ isReady, startTime, abortController }, time) {
    if (!isReady && (time < startTime - 1 || time > startTime + PREPARED_SECONDS)) abortController?.abort();
}

/**
 * Takes back what takeSource returned. The beginning of a video that was only watched for a moment is kept,
 * so that swiping back is fast too.
 * @param {object} preparation What takeSource returned.
 * @param {number} time The position in seconds where the video continues.
 */
export function returnSource(preparation, time) {
    const { item, files, isReady, startTime, endTime } = preparation;
    if (!isReady) preparation.abortController?.abort();
    if (isReady && files.size && time >= startTime && endTime - time >= PREPARED_SECONDS / 2) preparations.set(item.Id, preparation);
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

            this.context = context;
            const start = performance.now();
            file.then(data => {
                if (!this.#isActive) return;
                const now = performance.now();
                const size = data.byteLength ?? data.length;
                Object.assign(this.stats, { loaded: size, total: size });
                // The real time to send it shows how fast the connection is, also when it was ready before
                const first = now - (file.sendTime || 0);
                this.stats.loading = { start: Math.min(start, first), first, end: now };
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
