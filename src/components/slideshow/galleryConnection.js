/**
 * Finds out whether the connection to the server is fast enough for the best quality of the gallery.
 * @module components/slideshow/galleryConnection
 */
import { ServerConnections } from 'lib/jellyfin-apiclient';

/** Below this many bits per second, a video of 10 Mbps starts late and has hardly any reserve. */
const SLOW_SPEED = 16000000;
/** A connection that was slow has to be a bit faster than that, so that the quality doesn't go back and forth. */
const FAST_SPEED = 20000000;

/** The speed of the parts varies, and is never higher than the connection allows, so the best of the last ones counts. */
const SAMPLES = 5;
/** Smaller files say little about the speed. */
const MIN_SAMPLE_SIZE = 100000;
/** How long the speed is remembered while nothing is loaded. */
const MAX_AGE = 10 * 60 * 1000;

const TEST_SIZE = 1000000;
/** The test ends after this time, counted from the first byte. */
const TEST_TIME = 300;
/** The longest wait for the first byte. */
const MAX_TEST_WAIT = 1000;
/** A slow connection is tested again after this time. */
const TEST_INTERVAL = 60 * 1000;

let samples = [];
let isSlow = false;
let lastSample = -Infinity;
let lastTest = -Infinity;
let test = null;

/** Forgets the speed, for example because the device uses another network. */
export function resetConnection() {
    samples = [];
    isSlow = false;
    lastSample = -Infinity;
    lastTest = -Infinity;
    test = null;
}

function isKnown() {
    return samples.length > 0 && performance.now() - lastSample < MAX_AGE;
}

/** Whether the connection is known to be slow. */
export function isConnectionSlow() {
    return isKnown() && isSlow;
}

function addSpeed(speed) {
    // What was measured long ago may not be true any more
    if (!isKnown()) {
        samples = [];
        isSlow = false;
    }
    samples = [ ...samples, speed ].slice(-SAMPLES);
    lastSample = performance.now();
    isSlow = Math.max(...samples) < (isSlow ? FAST_SPEED : SLOW_SPEED);
}

/**
 * Remembers how fast a file was sent.
 * @param {number} size The size in bytes.
 * @param {number} time How long it took to send it, without the time to convert it, in milliseconds.
 */
export function addSpeedSample(size, time) {
    if (size >= MIN_SAMPLE_SIZE) addSpeed(size * 8000 / Math.max(time, 1));
}

/** Loads some data. A connection needs a moment to reach its speed, so only the later half counts. */
async function runTest() {
    const apiClient = ServerConnections.currentApiClient();
    /* eslint-disable-next-line compat/compat */
    const abortController = new AbortController();
    let timer = setTimeout(() => abortController.abort(), MAX_TEST_WAIT);
    const chunks = [];
    let size = 0;
    try {
        const response = await fetch(apiClient.getUrl('Playback/BitrateTest', { Size: TEST_SIZE }), {
            headers: { Authorization: `MediaBrowser Token="${apiClient.accessToken()}"` },
            cache: 'no-store',
            signal: abortController.signal
        });
        if (!response.ok) return;

        const reader = response.body.getReader();
        for (;;) {
            const { done, value } = await reader.read();
            if (done) break;
            if (!chunks.length) {
                clearTimeout(timer);
                timer = setTimeout(() => abortController.abort(), TEST_TIME);
            }
            size += value.length;
            chunks.push({ size, time: performance.now() });
        }
    } catch (err) {
        // What arrived until the time was over still counts
        if (err.name !== 'AbortError') throw err;
    } finally {
        clearTimeout(timer);
    }
    if (!chunks.length) return;

    const middle = chunks.find(chunk => chunk.size >= size / 2);
    const from = middle.size < size ? middle : { size: 0, time: chunks[0].time };
    addSpeed((size - from.size) * 8000 / Math.max(performance.now() - from.time, 1));
}

function startTest() {
    lastTest = performance.now();
    const current = runTest().catch(err => {
        console.debug('[GalleryConnection] the test failed', err);
    }).finally(() => {
        if (test === current) test = null;
    });
    test = current;
}

/** Measures the speed if it is not known. Resolves when it is, or when the test took too long. */
export async function measureConnection() {
    if (isKnown()) return;
    if (!test) startTest();
    await test;
}

/** Tests a slow connection again from time to time, because the small files of the lower quality say little. */
export function recheckSlowConnection() {
    if (isConnectionSlow() && !test && performance.now() - lastTest >= TEST_INTERVAL) startTest();
}

// Safari doesn't have it, and then the speed is only forgotten after a while
const { connection } = navigator;
let networkType = connection?.type;
connection?.addEventListener?.('change', () => {
    // The event also comes when only the estimates of the browser change
    if (connection.type !== networkType) resetConnection();
    networkType = connection.type;
});
