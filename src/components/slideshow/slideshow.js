/**
 * Image viewer component
 * @module components/slideshow/slideshow
 */
import { getLibraryApi } from '@jellyfin/sdk/lib/utils/api/library-api';
import screenfull from 'screenfull';

import { AppFeature } from 'constants/appFeature';
import { ServerConnections } from 'lib/jellyfin-apiclient';
import { randomInt } from 'utils/number';
import { queryClient } from 'utils/query/queryClient';

import dialogHelper from '../dialogHelper/dialogHelper';
import inputManager from '../../scripts/inputManager';
import layoutManager from '../layoutManager';
import focusManager from '../focusManager';
import browser from '../../scripts/browser';
import { appHost } from '../apphost';
import dom from '../../utils/dom';
import Events from '../../utils/events';
import globalize from '../../lib/globalize';
import datetime from '../../scripts/datetime';
import { isAndroidApp } from '../../scripts/phoneDownload';
import { playbackManager } from '../playback/playbackmanager';
import { appRouter } from '../router/appRouter';

import actionsheet from '../actionSheet/actionSheet';
import toast from '../toast/toast';
import GalleryVideo, { canOpenInExternalPlayer, getActiveQuality, getQuality, isAutoNextEnabled, setAutoNextEnabled, setQuality } from './galleryVideo';
import { Quality } from './galleryQuality';
import { hideCurtain } from './galleryCurtain';

import './style.scss';
import 'material-design-icons-iconfont';
import '../../elements/emby-button/paper-icon-button-light';

/**
 * Name of transition event.
 */
const transitionEndEventName = dom.whichTransitionEvent();

/**
 * Flag to use fake image to fix blurry zoomed image.
 * At least WebKit doesn't restore quality for zoomed images.
 */
const useFakeZoomImage = browser.safari;

/**
 * Retrieves an item's image URL from the API.
 * @param {object|string} item - Item used to generate the image URL.
 * @param {object} options - Options of the image.
 * @param {object} apiClient - API client instance used to retrieve the image.
 * @returns {null|string} URL of the item's image.
 */
function getImageUrl(item, options, apiClient) {
    options = options || {};
    options.type = options.type || 'Primary';

    if (typeof (item) === 'string') {
        return apiClient.getScaledImageUrl(item, options);
    }

    if (item.ImageTags?.[options.type]) {
        options.tag = item.ImageTags[options.type];
        return apiClient.getScaledImageUrl(item.Id, options);
    }

    if (options.type === 'Primary' && item.AlbumId && item.AlbumPrimaryImageTag) {
        options.tag = item.AlbumPrimaryImageTag;
        return apiClient.getScaledImageUrl(item.AlbumId, options);
    }

    return null;
}

/**
 * Retrieves a backdrop's image URL from the API.
 * @param {object} item - Item used to generate the image URL.
 * @param {object} options - Options of the image.
 * @param {object} apiClient - API client instance used to retrieve the image.
 * @returns {null|string} URL of the item's backdrop.
 */
function getBackdropImageUrl(item, options, apiClient) {
    options = options || {};
    options.type = options.type || 'Backdrop';

    // If not resizing, get the original image
    if (!options.maxWidth && !options.width && !options.maxHeight && !options.height && !options.fillWidth && !options.fillHeight) {
        options.quality = 100;
    }

    if (item.BackdropImageTags?.length) {
        options.index = randomInt(0, item.BackdropImageTags.length - 1);
        options.tag = item.BackdropImageTags[options.index];
        return apiClient.getScaledImageUrl(item.Id, options);
    }

    return null;
}

/**
 * Dispatches a request for an item's image to its respective handler.
 * @param {object} item - Item used to generate the image URL.
 * @returns {string} URL of the item's image.
 */
function getImgUrl(item, user) {
    const api = ServerConnections.getApi(item.ServerId);
    const apiClient = ServerConnections.getApiClient(item);
    const imageOptions = {};

    if (item.BackdropImageTags?.length) {
        return getBackdropImageUrl(item, imageOptions, apiClient);
    } else {
        if (api && item.MediaType === 'Photo' && !item.NeedsPreview && user?.Policy.EnableContentDownloading) {
            return getLibraryApi(api).getDownloadUrl({ itemId: item.Id });
        }
        imageOptions.type = 'Primary';
        return getImageUrl(item, imageOptions, apiClient);
    }
}

/** Gets the address of the file of a photo or video. What the gallery shows can be a preview or a thumbnail. */
function getOriginalFileUrl(item) {
    const api = ServerConnections.getApi(item.ServerId);
    if (!api || (item.MediaType !== 'Photo' && item.MediaType !== 'Video')) return null;
    return getLibraryApi(api).getDownloadUrl({ itemId: item.Id });
}

const TICKS_PER_SECOND = 10000000;

/** Moving images lose their motion when the server resizes them. */
const ANIMATED_FILE = /\.(gif|webp|png|apng)$/i;

/**
 * Finds a version of a photo that fits the screen, which loads much faster than the original.
 * @param {object} item - The photo.
 * @returns {string|null} URL of the version, or null if only the original should be shown.
 */
function getScreenImageUrl(item) {
    if (item.MediaType !== 'Photo' || !item.ImageTags?.Primary || ANIMATED_FILE.test(item.Path || '')) return null;

    // Room for turning the phone
    const size = Math.round(Math.max(window.screen.width, window.screen.height) * Math.min(window.devicePixelRatio || 1, 3));
    return ServerConnections.getApiClient(item.ServerId).getUrl(`Items/${item.Id}/Images/Primary`, {
        maxWidth: size,
        maxHeight: size,
        quality: 90,
        tag: item.ImageTags.Primary
    });
}

/** The names of the qualities, in the order of the menu. */
const QUALITY_NAMES = {
    [Quality.Auto]: { name: 'Auto', details: 'GalleryQualityAutoHelp' },
    [Quality.P1080F60]: { name: 'GalleryQuality1080p60', shortName: '1080p 60', details: 'GalleryQuality1080p60Help' },
    [Quality.P1080F30]: { name: 'GalleryQuality1080p30', shortName: '1080p 30', details: 'GalleryQuality1080p30Help' },
    [Quality.P720F30]: { name: 'GalleryQuality720p30', shortName: '720p', details: 'GalleryQuality720p30Help' },
    [Quality.Original]: { name: 'GalleryOriginal', details: 'GalleryOriginalHelp' }
};

/** Names the chosen quality, and what Auto takes. */
function getQualityLabel(activeQuality) {
    const quality = getQuality();
    const { name, shortName } = QUALITY_NAMES[quality];
    const label = shortName || globalize.translate(name);
    // Show that Auto had to give in
    return quality === Quality.Auto && activeQuality === Quality.P720F30 ? `${label} · 720p` : label;
}

function isVideo(item) {
    return item?.MediaType === 'Video';
}

/**
 * Generates a button using the specified icon, classes and properties.
 * @param {string} icon - Name of the material icon on the button
 * @param {string} cssClass - CSS classes to assign to the button
 * @param {boolean} canFocus - Flag to set the tabindex attribute on the button to -1.
 * @param {boolean} autoFocus - Flag to set the autofocus attribute on the button.
 * @returns {string} The HTML markup of the button.
 */
function getIcon(icon, cssClass, canFocus, autoFocus, title) {
    const tabIndex = canFocus ? '' : ' tabindex="-1"';
    autoFocus = autoFocus ? ' autofocus' : '';
    title = title ? ` title="${globalize.translate(title)}" aria-label="${globalize.translate(title)}"` : '';
    return '<button is="paper-icon-button-light" class="autoSize ' + cssClass + '"' + tabIndex + autoFocus + title + '><span class="material-icons slideshowButtonIcon ' + icon + '" aria-hidden="true"></span></button>';
}

/**
 * Sets the viewport meta tag to enable or disable scaling by the user.
 * @param {boolean} scalable - Flag to set the scalability of the viewport.
 */
function setUserScalable(scalable) {
    try {
        appHost.setUserScalable(scalable);
    } catch (err) {
        console.error('error in appHost.setUserScalable: ' + err);
    }
}

export default function (options) {
    const self = this;
    /** Initialized instance of Swiper. */
    let swiperInstance;
    /** Initialized instance of the dialog containing the Swiper instance. */
    let dialog;
    /** Options of the slideshow components */
    let currentOptions;
    /** ID of the timeout used to hide the OSD. */
    let hideTimeout;
    /** Last coordinates of the mouse pointer. */
    let lastMouseMoveData;
    /** Plays the videos, unless the slideshow has none or can't be controlled. */
    let galleryVideo;
    /** Whether the slideshow goes on by itself, also across videos. */
    let isRunning = false;
    /** Set while the slideshow itself changes the slide. */
    let isAdvancing = false;
    /** Whether the position slider is being dragged. */
    let isSeeking = false;
    /** Whether the menu of the qualities is open. */
    let isMenuOpen = false;
    /** ID of the timeout that shows the OSD when a video keeps loading. */
    let loadingTimeout;
    /** Whether the last change went forward (1) or back (-1). */
    let direction = 1;
    /** Whether the current video had already failed at the last update. */
    let wasFailed = false;
    /** The item of the last slide that was shown. */
    let shownItem = null;
    /** Elements that are being hidden. */
    const hidingElements = new WeakSet();
    /** Items whose heart was tapped, until the server has saved it. */
    const changingFavorites = new WeakSet();

    /**
     * Creates the HTML markup for the dialog and the OSD.
     * @param {Object} options - Options used to create the dialog and slideshow.
     */
    function createElements(slideshowOptions) {
        currentOptions = slideshowOptions;

        dialog = dialogHelper.createDialog({
            exitAnimationDuration: slideshowOptions.interactive ? 400 : 800,
            size: 'fullscreen',
            autoFocus: false,
            scrollY: false,
            entryAnimation: 'fadein',
            exitAnimation: 'fadeout',
            removeOnClose: true
        });

        dialog.classList.add('slideshowDialog');

        let html = '';

        html += '<div class="slideshowSwiperContainer"><div class="swiper-wrapper"></div></div>';

        if (slideshowOptions.interactive && !layoutManager.tv) {
            html += getIcon('keyboard_arrow_left', 'btnSlideshowPrevious slideshowButton hide-mouse-idle-tv', true, false, 'Previous');
            html += getIcon('keyboard_arrow_right', 'btnSlideshowNext slideshowButton hide-mouse-idle-tv', true, false, 'Next');

            html += '<div class="slideshowTopBar">';
            html += getIcon('close', 'slideshowButton btnSlideshowExit hide-mouse-idle-tv', true, false, 'ButtonClose');
            html += '<span class="slideshowCounter" dir="ltr"></span>';
            if (!slideshowOptions.slides) {
                html += getIcon('favorite_border', 'btnFavorite slideshowButton', true, false, 'AddToFavorites');
            }
            html += getIcon('slideshow', 'btnSlideshowPause slideshowButton', true, true, 'GalleryStartSlideshow');
            if (appHost.supports(AppFeature.Sharing)) {
                html += getIcon('share', 'btnShare slideshowButton', true, false, 'Share');
            }
            if (appHost.supports(AppFeature.FileDownload) && slideshowOptions.user?.Policy.EnableContentDownloading) {
                html += getIcon('file_download', 'btnDownload slideshowButton', true, false, 'Download');
            }
            if (slideshowOptions.onHideItem) {
                html += getIcon('visibility_off', 'btnHideItem slideshowButton', true, false, 'MemoryHideItem');
            }
            if (screenfull.isEnabled) {
                html += getIcon('fullscreen', 'btnFullscreen slideshowButton', true, false, 'Fullscreen');
                html += getIcon('fullscreen_exit', 'btnFullscreenExit slideshowButton hide', true, false, 'ExitFullscreen');
            }
            if (!slideshowOptions.slides) {
                html += getIcon('info_outline', 'btnSlideshowInfo slideshowButton', true, false, 'ButtonInfo');
            }
            html += '</div>';

            if (hasVideos()) html += getVideoControlsHtml();
        } else {
            html += '<div class="slideshowImage"></div><h1 class="slideshowImageText"></h1>';
        }

        dialog.innerHTML = html;

        if (slideshowOptions.interactive && !layoutManager.tv) {
            dialog.querySelector('.btnSlideshowExit').addEventListener('click', function () {
                dialogHelper.close(dialog);
            });

            dialog.querySelector('.btnSlideshowPrevious')?.addEventListener('click', getClickHandler(null));
            dialog.querySelector('.btnSlideshowNext')?.addEventListener('click', getClickHandler(null));

            const btnPause = dialog.querySelector('.btnSlideshowPause');
            if (btnPause) {
                btnPause.addEventListener('click', getClickHandler(playPause));
            }

            dialog.querySelector('.btnSlideshowInfo')?.addEventListener('click', showInfo);

            dialog.querySelector('.btnFavorite')?.addEventListener('click', getClickHandler(toggleFavorite));

            const btnDownload = dialog.querySelector('.btnDownload');
            if (btnDownload) {
                btnDownload.addEventListener('click', getClickHandler(download));
            }

            dialog.querySelector('.btnHideItem')?.addEventListener('click', getClickHandler(() => {
                slideshowOptions.onHideItem(getCurrentItem());
            }));

            const btnShare = dialog.querySelector('.btnShare');
            if (btnShare) {
                btnShare.addEventListener('click', getClickHandler(share));
            }

            const btnFullscreen = dialog.querySelector('.btnFullscreen');
            if (btnFullscreen) {
                btnFullscreen.addEventListener('click', getClickHandler(fullscreen));
            }

            const btnFullscreenExit = dialog.querySelector('.btnFullscreenExit');
            if (btnFullscreenExit) {
                btnFullscreenExit.addEventListener('click', getClickHandler(fullscreenExit));
            }

            if (screenfull.isEnabled) {
                screenfull.on('change', function () {
                    toggleFullscreenButtons(screenfull.isFullscreen);
                });
            }
        }

        if (dialog.querySelector('.galleryVideoControls')) initVideo();
        if (dialog.querySelector('.slideshowTopBar')) initTaps();

        setUserScalable(true);

        dialogHelper.open(dialog).then(function () {
            setUserScalable(false);
        });

        inputManager.on(window, onInputCommand);
        /* eslint-disable-next-line compat/compat */
        document.addEventListener((window.PointerEvent ? 'pointermove' : 'mousemove'), onPointerMove);

        document.addEventListener('keydown', onKeyDown, true);

        dialog.addEventListener('close', onDialogClosed);

        loadSwiper(dialog, options);

        if (layoutManager.desktop) {
            dialog.querySelector('.slideshowTopBar')?.classList.add('hide');
        }

        const btnSlideshowPrevious = dialog.querySelector('.btnSlideshowPrevious');
        if (btnSlideshowPrevious) btnSlideshowPrevious.classList.add('hide');
        const btnSlideshowNext = dialog.querySelector('.btnSlideshowNext');
        if (btnSlideshowNext) btnSlideshowNext.classList.add('hide');
    }

    function hasVideos() {
        return !!currentOptions.items?.some(isVideo);
    }

    function getCurrentItem() {
        return currentOptions.items?.[swiperInstance?.activeIndex ?? currentOptions.startIndex ?? 0];
    }

    /** Shows the position in the folder, and the buttons for this type of item. */
    function updateTopBar() {
        const counter = dialog?.querySelector('.slideshowCounter');
        if (!counter) return;

        const count = (currentOptions.slides || currentOptions.items).length;
        counter.textContent = count > 1 ? `${(swiperInstance?.activeIndex ?? currentOptions.startIndex ?? 0) + 1} / ${count}` : '';
        // Videos have their own play button
        dialog.querySelector('.btnSlideshowPause').classList.toggle('hide', !!galleryVideo && isVideo(getCurrentItem()));
        updateFavorite();
    }

    /** Shows whether the current photo or video is a favorite. */
    function updateFavorite() {
        const button = dialog?.querySelector('.btnFavorite');
        if (!button) return;

        const isFavorite = !!getCurrentItem()?.UserData?.IsFavorite;
        const icon = button.querySelector('.material-icons');
        icon.classList.toggle('favorite', isFavorite);
        icon.classList.toggle('favorite_border', !isFavorite);
        button.classList.toggle('isFavorite', isFavorite);
        button.setAttribute('aria-pressed', isFavorite);
        button.title = globalize.translate(isFavorite ? 'Favorite' : 'AddToFavorites');
        button.setAttribute('aria-label', globalize.translate('Favorite'));
    }

    /** Makes the current photo or video a favorite, or takes it back. The heart changes right away. */
    async function toggleFavorite() {
        const item = getCurrentItem();
        if (!item || changingFavorites.has(item)) return;

        const { UserData: before } = item;
        const isFavorite = !before?.IsFavorite;
        changingFavorites.add(item);
        item.UserData = { ...before, IsFavorite: isFavorite };
        updateFavorite();
        try {
            const apiClient = ServerConnections.getApiClient(item.ServerId);
            const userId = apiClient.getCurrentUserId();
            await apiClient.updateFavoriteStatus(userId, item.Id, isFavorite);
            void queryClient.invalidateQueries({ queryKey: [ 'User', userId, 'Items' ] });
        } catch (err) {
            console.error('[slideshow] failed to change the favorite', err);
            item.UserData = before;
            toast(globalize.translate('ErrorDefault'));
        }
        changingFavorites.delete(item);
        updateFavorite();
    }

    /** Generates the controls that are shown on top of videos. */
    function getVideoControlsHtml() {
        let html = '<div class="galleryVideoControls hide"><div class="galleryVideoBottom">';
        html += '<button type="button" class="btnGalleryPlay"><span class="material-icons pause" aria-hidden="true"></span></button>';
        html += '<div class="galleryVideoPosition">';
        html += '<span class="galleryVideoTime">0:00</span>';
        html += `<input type="range" class="galleryVideoSlider swiper-no-swiping" min="0" max="1000" value="0" step="1" aria-label="${globalize.translate('GalleryPosition')}">`;
        html += '<span class="galleryVideoDuration"></span>';
        html += '</div>';
        html += '<div class="galleryVideoOptions">';
        html += '<button type="button" class="galleryChip btnGalleryQuality"><span class="galleryChipLabel"><span class="material-icons settings" aria-hidden="true"></span><span class="galleryQualityName"></span></span></button>';
        html += `<button type="button" role="switch" class="galleryChip btnGalleryAutoNext"><span class="galleryChipLabel">${globalize.translate('GalleryAutoNext')}<span class="gallerySwitch" aria-hidden="true"></span></span></button>`;
        if (canOpenInExternalPlayer()) {
            html += `<button type="button" class="galleryChip galleryChip-vlc btnGalleryVlc"><span class="galleryChipLabel">${globalize.translate('GalleryOpenInVlc')}</span></button>`;
        }
        html += '</div></div></div>';
        html += '<div class="galleryRing hide"></div>';
        html += '<div class="galleryVideoMessage hide" role="status"></div>';
        return html;
    }

    function initVideo() {
        galleryVideo = new GalleryVideo({
            onChange: updateVideoControls,
            onEnded: onVideoEnded
        });

        dialog.querySelector('.btnGalleryPlay').addEventListener('click', getClickHandler(() => galleryVideo.togglePlay()));

        const slider = dialog.querySelector('.galleryVideoSlider');
        slider.addEventListener('input', () => {
            isSeeking = true;
            showOsd();
            updateVideoControls();
        });
        slider.addEventListener('change', () => {
            isSeeking = false;
            galleryVideo.seek(slider.value / 1000 * galleryVideo.duration);
        });

        dialog.querySelector('.btnGalleryQuality').addEventListener('click', getClickHandler(showQualityMenu));

        dialog.querySelector('.btnGalleryAutoNext').addEventListener('click', getClickHandler(() => {
            setAutoNextEnabled(!isAutoNextEnabled());
            if (!isAutoNextEnabled()) isRunning = false;
            updateVideoControls();
        }));

        dialog.querySelector('.btnGalleryVlc')?.addEventListener('click', openInExternalPlayer);
    }

    /** A tap on the picture shows or hides the controls. A click with the mouse plays or pauses a video. */
    function initTaps() {
        const swiperContainer = dialog.querySelector('.slideshowSwiperContainer');
        let wasOsdHidden = false;
        swiperContainer.addEventListener('pointerdown', () => {
            const topBar = dialog.querySelector('.slideshowTopBar');
            wasOsdHidden = topBar.classList.contains('hide') || hidingElements.has(topBar);
        });
        swiperContainer.addEventListener('click', e => {
            // The second tap of a double tap zooms
            if (e.detail > 1 && !galleryVideo?.item) return;

            if (e.pointerType === 'touch') {
                if (wasOsdHidden) showOsd();
                else hideOsd(true);
            } else if (galleryVideo?.item) {
                showOsd();
                galleryVideo.togglePlay();
            }
        });
    }

    function showQualityMenu() {
        isMenuOpen = true;
        actionsheet.show({
            title: globalize.translate('GalleryVideoQuality'),
            dialogClass: 'galleryQualityMenu',
            items: Object.entries(QUALITY_NAMES).map(([ id, { name, details } ]) => ({
                id,
                name: globalize.translate(name),
                secondaryText: globalize.translate(details),
                selected: id === getQuality()
            }))
        }).then(id => {
            if (!id || !galleryVideo) return;

            const before = galleryVideo.quality;
            setQuality(id);
            if (getActiveQuality() !== before) galleryVideo.retry();
            updateVideoControls();
        }).catch(() => { /* Nothing was chosen */ }).finally(() => {
            isMenuOpen = false;
        });
    }

    /** Shows the state of the current video. */
    function updateVideoControls() {
        if (!dialog || !galleryVideo) return;

        const visible = !!galleryVideo.item;
        const { duration, loading, failed, paused } = galleryVideo;
        const slider = dialog.querySelector('.galleryVideoSlider');
        const time = isSeeking ? slider.value / 1000 * duration : galleryVideo.currentTime;

        if (!isSeeking) slider.value = duration ? Math.round(time / duration * 1000) : 0;
        slider.style.setProperty('--position', `${slider.value / 10}%`);
        const timeText = datetime.getDisplayRunningTime(time * TICKS_PER_SECOND);
        const durationText = datetime.getDisplayRunningTime(duration * TICKS_PER_SECOND);
        dialog.querySelector('.galleryVideoTime').textContent = timeText;
        dialog.querySelector('.galleryVideoDuration').textContent = durationText;
        slider.setAttribute('aria-valuetext', `${timeText} / ${durationText}`);

        const qualityLabel = getQualityLabel(galleryVideo.quality || getActiveQuality());
        dialog.querySelector('.galleryQualityName').textContent = qualityLabel;
        dialog.querySelector('.btnGalleryQuality').setAttribute('aria-label', globalize.translate('GalleryQuality', qualityLabel));
        dialog.querySelector('.btnGalleryAutoNext').setAttribute('aria-checked', isAutoNextEnabled());

        const btnPlay = dialog.querySelector('.btnGalleryPlay');
        const [ icon, title ] = getPlayButtonState(failed, paused);
        btnPlay.classList.toggle('btnGalleryPlay-loading', loading && !failed);
        btnPlay.firstElementChild.className = `material-icons ${icon}`;
        btnPlay.title = globalize.translate(title);
        btnPlay.setAttribute('aria-label', btnPlay.title);

        showOsdWhenStuck(visible && loading, visible && failed);
        if (visible) prepareNext();

        const isWaiting = visible && loading && !failed;
        dialog.querySelector('.galleryRing').classList.toggle('hide', !isWaiting);
        const message = dialog.querySelector('.galleryVideoMessage');
        message.classList.toggle('hide', !isWaiting && !(visible && failed));
        // The text only shows up when it takes long
        message.classList.toggle('galleryVideoMessage-waiting', isWaiting);
        message.textContent = globalize.translate(failed ? 'GalleryVideoFailed' : 'GalleryVideoLoading');
    }

    function getPlayButtonState(failed, paused) {
        if (failed) return [ 'refresh', 'Retry' ];
        return paused ? [ 'play_arrow', 'Play' ] : [ 'pause', 'ButtonPause' ];
    }

    /** Offers the other qualities and the other player when a video keeps loading or fails. */
    function showOsdWhenStuck(loading, failed) {
        if (!loading) {
            clearTimeout(loadingTimeout);
            loadingTimeout = null;
        }
        if (failed && !wasFailed) showOsd();
        wasFailed = failed;

        if (loading && !loadingTimeout) {
            loadingTimeout = setTimeout(() => {
                if (galleryVideo?.item && galleryVideo.loading) showOsd();
            }, 1500);
        }
    }

    /** Gets the videos ready that are close to the current slide, first those in the direction of the last change. */
    function prepareNext() {
        if (!galleryVideo || !swiperInstance || swiperInstance.destroyed) return;

        const { items } = currentOptions;
        const { activeIndex } = swiperInstance;
        // The next two for quick swipes, and the one before for swiping back
        const nearby = [1, 2, -1].map(step => items[activeIndex + step * direction]).filter(isVideo);
        const isNextNeeded = direction > 0 && isVideo(items[activeIndex + 1]) && (isRunning || isAutoNextEnabled());
        galleryVideo.prepareNext(nearby, isNextNeeded);
    }

    /** Starts the video of the current slide, or stops the last one if this slide is a photo. */
    function onSlideShown() {
        if (!swiperInstance) return;

        const item = getCurrentItem();
        updateTopBar();
        // Photos and videos show the same buttons for the same time, except while the slideshow goes on by itself
        const isNew = item !== shownItem;
        const isUndisturbed = isRunning && !!shownItem;
        shownItem = item;
        if (isNew && !isUndisturbed) setTimeout(() => dialog && swiperInstance && showOsd());
        if (!galleryVideo) return;

        if (!isVideo(item)) {
            galleryVideo.close();
            dialog.querySelector('.galleryVideoControls').classList.add('hide');
            updateVideoControls();
            prepareNext();
            if (isRunning && !swiperInstance.autoplay?.running) swiperInstance.autoplay?.start();
            return;
        }

        // Videos go on when they end, not after a fixed time
        swiperInstance.autoplay?.stop();
        if (galleryVideo.item === item) return;
        const slide = getSlideElement(swiperInstance.activeIndex);
        if (slide) galleryVideo.open(item, slide);
    }

    function getSlideElement(index) {
        return dialog.querySelector(`.swiper-slide[data-itemid="${currentOptions.items[index].Id}"]`);
    }

    function onVideoEnded() {
        if (!swiperInstance || swiperInstance.isEnd || (!isRunning && !isAutoNextEnabled())) {
            // Offer to play it again
            showOsd();
            return;
        }

        isRunning = true;
        isAdvancing = true;
        swiperInstance.slideNext();
        isAdvancing = false;
    }

    /** Someone took over, so the slideshow does not go on by itself anymore. */
    function onUserAction() {
        isRunning = false;
        if (swiperInstance?.autoplay?.running) swiperInstance.autoplay.stop();
    }

    function openInExternalPlayer() {
        const { item } = galleryVideo;
        if (!item) return;

        const startPositionTicks = Math.round(galleryVideo.currentTime * TICKS_PER_SECOND);
        // The other player gets the connection for itself
        galleryVideo.suspend();

        if (window.ExternalPlayer.isEnabled()) {
            const onStopped = (_e, { state }) => {
                Events.off(playbackManager, 'playbackstop', onStopped);
                const position = state?.PlayState?.PositionTicks;
                if (galleryVideo?.item === item && galleryVideo.suspended && position > 0) {
                    galleryVideo.seek(position < item.RunTimeTicks ? position / TICKS_PER_SECOND : 0);
                }
            };
            Events.on(playbackManager, 'playbackstop', onStopped);

            playbackManager.play({
                ids: [ item.Id ],
                serverId: item.ServerId,
                startPositionTicks,
                fullscreen: true
            }).catch(() => Events.off(playbackManager, 'playbackstop', onStopped));
        } else {
            // The app is set to use its own player for everything else
            window.ExternalPlayer.initPlayer(JSON.stringify({ ids: [ item.Id ], startPositionTicks }));
        }
    }

    /** Opens the page of the current item. */
    function showInfo() {
        const item = getCurrentItem();
        dialog.addEventListener('close', () => appRouter.showItem(item), { once: true });
        dialogHelper.close(dialog);
    }

    /** Replaces the photo that fits the screen with the original once someone looks closer. */
    function loadOriginal(imageEl) {
        const original = imageEl?.getAttribute('data-original');
        if (!original) return;

        imageEl.removeAttribute('data-original');
        const image = new Image();
        image.onload = () => {
            imageEl.src = original;
        };
        image.src = original;
    }

    function setSlideshowButton(isPlaying) {
        const button = dialog?.querySelector('.btnSlideshowPause');
        if (!button) return;

        button.firstElementChild.classList.toggle('pause', isPlaying);
        button.firstElementChild.classList.toggle('slideshow', !isPlaying);
        button.title = globalize.translate(isPlaying ? 'GalleryPauseSlideshow' : 'GalleryStartSlideshow');
        button.setAttribute('aria-label', button.title);
    }

    /**
     * Handles OSD changes when the autoplay is started.
     */
    function onAutoplayStart() {
        setSlideshowButton(true);
    }

    /**
     * Handles OSD changes when the autoplay is stopped.
     */
    function onAutoplayStop() {
        setSlideshowButton(false);
    }

    /**
     * Handles zoom changes.
     */
    function onZoomChange(swiper, scale, imageEl, slideEl) {
        const zoomImage = slideEl.querySelector('.swiper-zoom-fakeimg');

        if (zoomImage) {
            zoomImage.style.width = zoomImage.style.height = scale * 100 + '%';

            if (scale > 1) {
                if (zoomImage.classList.contains('swiper-zoom-fakeimg-hidden')) {
                    // Await for Swiper style changes
                    setTimeout(() => {
                        const callback = () => {
                            imageEl.removeEventListener(transitionEndEventName, callback);
                            zoomImage.classList.remove('swiper-zoom-fakeimg-hidden');
                        };

                        // Swiper set 'transition-duration: 300ms' for auto zoom
                        // and 'transition-duration: 0s' for touch zoom
                        const transitionDuration = parseFloat(imageEl.style.transitionDuration.replace(/[a-z]/i, ''));

                        if (transitionDuration > 0) {
                            imageEl.addEventListener(transitionEndEventName, callback);
                        } else {
                            callback();
                        }
                    }, 0);
                }
            } else {
                zoomImage.classList.add('swiper-zoom-fakeimg-hidden');
            }
        }
    }

    /**
     * Initializes the Swiper instance and binds the relevant events.
     * @param {HTMLElement} dialog - Element containing the dialog.
     * @param {Object} options - Options used to initialize the Swiper instance.
     */
    function loadSwiper(dialogElement, swiperOptions) {
        let slides;
        if (currentOptions.slides) {
            slides = currentOptions.slides;
        } else {
            slides = currentOptions.items;
        }

        //eslint-disable-next-line import/no-unresolved
        import('swiper/css/bundle');

        // eslint-disable-next-line import/no-unresolved
        import('swiper/bundle').then(({ Swiper }) => {
            swiperInstance = new Swiper(dialogElement.querySelector('.slideshowSwiperContainer'), {
                direction: 'horizontal',
                // Loop is disabled due to the virtual slides option not supporting it.
                loop: false,
                zoom: {
                    minRatio: 1,
                    toggle: true
                },
                autoplay: swiperOptions.autoplay ?? !swiperOptions.interactive,
                keyboard: {
                    enabled: true
                },
                preloadImages: true,
                slidesPerView: 1,
                slidesPerColumn: 1,
                initialSlide: swiperOptions.startIndex || 0,
                speed: 240,
                navigation: {
                    nextEl: '.btnSlideshowNext',
                    prevEl: '.btnSlideshowPrevious'
                },
                // Virtual slides reduce memory consumption for large libraries while allowing preloading of images;
                virtual: {
                    slides: slides,
                    cache: true,
                    renderSlide: getSwiperSlideHtml,
                    addSlidesBefore: 1,
                    addSlidesAfter: 1
                }
            });

            swiperInstance.on('autoplayStart', onAutoplayStart);
            swiperInstance.on('autoplayStop', onAutoplayStop);

            swiperInstance.on('zoomChange', (_swiper, scale, imageEl) => {
                if (scale > 1) loadOriginal(imageEl);
            });
            swiperInstance.on('slideChange', () => {
                direction = swiperInstance.activeIndex < swiperInstance.previousIndex ? -1 : 1;
                if (galleryVideo?.item && galleryVideo.item !== getCurrentItem()) {
                    galleryVideo.close();
                    updateVideoControls();
                }
                if (!isAdvancing && !swiperInstance.autoplay?.running) isRunning = false;
                updateTopBar();
            });
            swiperInstance.on('sliderFirstMove', onUserAction);
            // A swipe already changes the slide while the finger moves, so only this event follows every change
            swiperInstance.on('transitionEnd', onSlideShown);
            isRunning = !!swiperInstance.autoplay?.running;
            onSlideShown();
            hideCurtainWhenReady();

            if (useFakeZoomImage) {
                swiperInstance.on('zoomChange', onZoomChange);
            }

            if (swiperInstance.autoplay?.running) onAutoplayStart();
        });
    }

    /** Uncovers the gallery as soon as the first picture is there. */
    function hideCurtainWhenReady() {
        const image = dialog.querySelector('.swiper-slide-active img');
        if (!image || image.complete) {
            hideCurtain();
            return;
        }
        image.addEventListener('load', hideCurtain, { once: true });
        image.addEventListener('error', hideCurtain, { once: true });
        // The ring and the buttons are more useful than a small picture
        setTimeout(hideCurtain, 1500);
    }

    /**
     * Renders the HTML markup of a slide for an item or a slide.
     * @param {Object} item - The item used to render the slide.
     * @returns {string} The HTML markup of the slide.
     */
    function getSwiperSlideHtml(item) {
        if (currentOptions.slides) {
            return getSwiperSlideHtmlFromSlide(item);
        } else {
            return getSwiperSlideHtmlFromItem(item);
        }
    }

    /**
     * Renders the HTML markup of a slide for an item.
     * @param {Object} item - Item used to generate the slide.
     * @returns {string} The HTML markup of the slide.
     */
    function getSwiperSlideHtmlFromItem(item) {
        return getSwiperSlideHtmlFromSlide({
            originalImage: getImgUrl(item, currentOptions.user),
            screenImage: useFakeZoomImage ? null : getScreenImageUrl(item),
            downloadUrl: getOriginalFileUrl(item),
            isVideo: !!galleryVideo && isVideo(item),
            Id: item.Id,
            ServerId: item.ServerId
        });
    }

    /**
     * Renders the HTML markup of a slide for a slide object.
     * @param {Object} item - Slide object used to generate the slide.
     * @returns {string} The HTML markup of the slide.
     */
    function getSwiperSlideHtmlFromSlide(item) {
        let html = '';
        const downloadUrl = item.downloadUrl ?? item.originalImage;
        html += '<div class="swiper-slide" data-download="' + downloadUrl + '" data-original="' + item.originalImage + '" data-itemid="' + item.Id + '" data-serverid="' + item.ServerId + '">';
        // Videos can't be zoomed
        html += item.isVideo ? '<div class="galleryVideoPoster">' : '<div class="swiper-zoom-container">';
        if (useFakeZoomImage) {
            html += `<div class="swiper-zoom-fakeimg swiper-zoom-fakeimg-hidden" style="background-image: url('${item.originalImage}')"></div>`;
        }
        if (item.screenImage && item.screenImage !== item.originalImage) {
            html += `<img src="${item.screenImage}" data-original="${item.originalImage}" class="swiper-slide-img">`;
        } else if (item.originalImage) {
            html += '<img src="' + item.originalImage + '" class="swiper-slide-img">';
        }
        html += '</div>';
        if (item.title || item.subtitle) {
            html += '<div class="slideText">';
            html += '<div class="slideTextInner">';
            if (item.title) {
                html += '<h1 class="slideTitle">';
                html += item.title;
                html += '</h1>';
            }
            if (item.description) {
                html += '<div class="slideSubtitle">';
                html += item.description;
                html += '</div>';
            }
            html += '</div>';
            html += '</div>';
        }
        html += '</div>';

        return html;
    }

    /**
     * Fetches the information of the currently displayed slide.
     * @returns {null|{itemId: string, shareUrl: string, serverId: string, url: string}} Object containing the information of the currently displayed slide.
     */
    function getCurrentImageInfo() {
        if (swiperInstance) {
            const slide = document.querySelector('.swiper-slide-active');

            if (slide) {
                return {
                    url: slide.getAttribute('data-download'),
                    shareUrl: slide.getAttribute('data-original'),
                    itemId: slide.getAttribute('data-itemid'),
                    serverId: slide.getAttribute('data-serverid')
                };
            }
            return null;
        } else {
            return null;
        }
    }

    /**
     * Starts a download for the currently displayed slide.
     */
    async function download() {
        const imageInfo = getCurrentImageInfo();
        const { download: downloadFiles } = await import('../../scripts/fileDownloader');

        let release;
        let isStarted = false;
        try {
            isStarted = await downloadFiles([ imageInfo ], () => {
                isMenuOpen = true;
                release = galleryVideo?.item ? galleryVideo.hold() : undefined;
            });
        } finally {
            isMenuOpen = false;
            // The Android app opens the browser for the file, and nobody watches a page in the background
            // eslint-disable-next-line compat/compat
            release?.(document.visibilityState !== 'hidden' && !(isStarted && isAndroidApp()));
        }
    }

    /**
     * Shares the currently displayed slide using the browser's built-in sharing feature.
     */
    function share() {
        const imageInfo = getCurrentImageInfo();

        navigator.share({
            url: imageInfo.shareUrl
        });
    }

    /**
     * Goes to fullscreen using screenfull plugin
     */
    function fullscreen() {
        if (!screenfull.isFullscreen) screenfull.request();
        toggleFullscreenButtons(true);
    }

    /**
     * Exits fullscreen using screenfull plugin
     */
    function fullscreenExit() {
        if (screenfull.isFullscreen) screenfull.exit();
        toggleFullscreenButtons(false);
    }

    /**
     * Updates the display of fullscreen buttons
     * @param {boolean} isFullscreen - Whether the wanted state of buttons is fullscreen or not
     */
    function toggleFullscreenButtons(isFullscreen) {
        const btnFullscreen = dialog.querySelector('.btnFullscreen');
        const btnFullscreenExit = dialog.querySelector('.btnFullscreenExit');
        if (btnFullscreen) {
            btnFullscreen.classList.toggle('hide', isFullscreen);
        }
        if (btnFullscreenExit) {
            btnFullscreenExit.classList.toggle('hide', !isFullscreen);
        }
    }

    /**
     * Starts the autoplay feature of the Swiper instance.
     */
    function play() {
        isRunning = true;
        if (galleryVideo?.item) {
            if (galleryVideo.paused) galleryVideo.togglePlay();
        } else if (swiperInstance.autoplay) {
            swiperInstance.autoplay.start();
        }
    }

    /**
     * Pauses the autoplay feature of the Swiper instance;
     */
    function pause() {
        isRunning = false;
        if (galleryVideo?.item) galleryVideo.pause();
        if (swiperInstance.autoplay) {
            swiperInstance.autoplay.stop();
        }
    }

    /**
     * Toggles the autoplay feature of the Swiper instance.
     */
    function playPause() {
        if (galleryVideo?.item) {
            galleryVideo.togglePlay();
            return;
        }

        const paused = !dialog.querySelector('.btnSlideshowPause .material-icons').classList.contains('pause');
        if (paused) {
            play();
        } else {
            pause();
        }
    }

    /**
     * Closes the dialog and destroys the Swiper instance.
     */
    function onDialogClosed() {
        clearTimeout(loadingTimeout);
        stopHideTimer();
        galleryVideo?.destroy();
        galleryVideo = null;
        document.removeEventListener('keydown', onKeyDown, true);

        // Exits fullscreen
        fullscreenExit();

        const swiper = swiperInstance;
        if (swiper) {
            swiper.destroy(true, true);
            swiperInstance = null;
        }

        inputManager.off(window, onInputCommand);
        /* eslint-disable-next-line compat/compat */
        document.removeEventListener((window.PointerEvent ? 'pointermove' : 'mousemove'), onPointerMove);

        currentOptions.onClose?.();
    }

    /**
     * Shows the OSD.
     */
    function showOsd() {
        const videoControls = galleryVideo?.item && dialog.querySelector('.galleryVideoControls');
        if (videoControls) slideToShow(videoControls);

        const topBar = dialog.querySelector('.slideshowTopBar');
        if (topBar) slideToShow(topBar, 'up');

        const left = dialog.querySelector('.btnSlideshowPrevious');
        if (left) slideToShow(left, 'left');

        const right = dialog.querySelector('.btnSlideshowNext');
        if (right) slideToShow(right, 'right');

        startHideTimer();
    }

    /** Whether the current video waits for someone, or may need another quality or player. */
    function needsControls() {
        return !!galleryVideo?.item && (galleryVideo.paused || galleryVideo.failed || galleryVideo.loading);
    }

    /**
     * Hides the OSD.
     * @param {boolean} [isWanted] - Whether someone asked for it, instead of the timer.
     */
    function hideOsd(isWanted = false) {
        // Keep the controls while they are needed
        if (isSeeking || isMenuOpen || (!isWanted && needsControls())) {
            startHideTimer();
            return;
        }

        const videoControls = dialog.querySelector('.galleryVideoControls');
        if (videoControls) slideToHide(videoControls);

        const topBar = dialog.querySelector('.slideshowTopBar');
        if (topBar) slideToHide(topBar, 'up');

        const left = dialog.querySelector('.btnSlideshowPrevious');
        if (left) slideToHide(left, 'left');

        const right = dialog.querySelector('.btnSlideshowNext');
        if (right) slideToHide(right, 'right');
    }

    /**
     * Starts the timer used to automatically hide the OSD.
     */
    function startHideTimer() {
        stopHideTimer();
        hideTimeout = setTimeout(() => hideOsd(), 3000);
    }

    /**
     * Stops the timer used to automatically hide the OSD.
     */
    function stopHideTimer() {
        if (hideTimeout) {
            clearTimeout(hideTimeout);
            hideTimeout = null;
        }
    }

    /**
     *
     * @param {string} [hiddenPosition] - Position of the hidden element compared to when it's visible ('down', 'up', 'left', 'right'), or nothing to only fade
     * @param {*} fadingOut - Whether it is fading out or in
     * @param {HTMLElement} element - Element to fade.
     * @returns {Array} Array of keyframes
     */
    function keyframesSlide(hiddenPosition, fadingOut, element) {
        const visible = { transform: 'translate(0,0)', opacity: '1' };
        // An element that only fades must not get a transform, because its children are positioned in the dialog
        if (!hiddenPosition) return fadingOut ? [{ opacity: '1' }, { opacity: '0' }] : [{ opacity: '0' }, { opacity: '1' }];

        const invisible = { opacity: '.3' };

        if (hiddenPosition === 'up' || hiddenPosition === 'down') {
            invisible['transform'] = 'translate3d(0,' + element.offsetHeight * (hiddenPosition === 'down' ? 1 : -1) + 'px,0)';
        } else if (hiddenPosition === 'left' || hiddenPosition === 'right') {
            invisible['transform'] = 'translate3d(' + element.offsetWidth * (hiddenPosition === 'right' ? 1 : -1) + 'px,0,0)';
        }

        return fadingOut ? [visible, invisible] : [invisible, visible];
    }

    /**
     * Shows the element by sliding it into view.
     * @param {HTMLElement} element - Element to show.
     * @param {string} [slideFrom] - Direction to slide from ('down', 'up', 'left', 'right')
     */
    function slideToShow(element, slideFrom) {
        hidingElements.delete(element);
        if (!element.classList.contains('hide')) {
            return;
        }

        element.classList.remove('hide');

        const onFinish = function () {
            const btnSlideshowPause = element.querySelector('.btnSlideshowPause');
            if (btnSlideshowPause && !btnSlideshowPause.classList.contains('hide') && !element.contains(document.activeElement)) {
                focusManager.focus(btnSlideshowPause);
            }
        };

        if (!element.animate) {
            onFinish();
            return;
        }

        requestAnimationFrame(function () {
            const keyframes = keyframesSlide(slideFrom, false, element);
            const timing = { duration: 300, iterations: 1, easing: 'ease-out' };
            element.animate(keyframes, timing).onfinish = onFinish;
        });
    }

    /**
     * Hides the element by sliding it out of view.
     * @param {HTMLElement} element - Element to hide.
     * @param {string} [slideInto] - Direction to slide into ('down', 'up', 'left', 'right')
     */
    function slideToHide(element, slideInto) {
        if (element.classList.contains('hide') || hidingElements.has(element)) {
            return;
        }

        hidingElements.add(element);
        const onFinish = function () {
            // It may have been shown again in the meantime
            if (hidingElements.delete(element)) element.classList.add('hide');
        };

        if (!element.animate) {
            onFinish();
            return;
        }

        requestAnimationFrame(function () {
            const keyframes = keyframesSlide(slideInto, true, element);
            const timing = { duration: 300, iterations: 1, easing: 'ease-out' };
            element.animate(keyframes, timing).onfinish = onFinish;
        });
    }

    /**
     * Shows the OSD when moving the mouse pointer or touching the screen.
     * @param {Event} event - Pointer movement event.
     */
    function onPointerMove(event) {
        const pointerType = event.pointerType || (layoutManager.mobile ? 'touch' : 'mouse');

        if (pointerType === 'mouse') {
            const eventX = event.screenX || 0;
            const eventY = event.screenY || 0;

            const obj = lastMouseMoveData;
            if (!obj) {
                lastMouseMoveData = {
                    x: eventX,
                    y: eventY
                };
                return;
            }

            // if coord are same, it didn't move
            if (Math.abs(eventX - obj.x) < 10 && Math.abs(eventY - obj.y) < 10) {
                return;
            }

            obj.x = eventX;
            obj.y = eventY;
        }
        showOsd();
    }

    /** Escape closes the slideshow, and the space bar plays and pauses videos. */
    function onKeyDown(event) {
        if (isMenuOpen) return;

        if (event.key === 'Escape' && !layoutManager.tv) {
            event.stopPropagation();
            dialogHelper.close(dialog);
            return;
        }

        if (event.key !== ' ' || !galleryVideo?.item || event.target.closest?.('button, input')) return;
        event.preventDefault();
        event.stopPropagation();
        showOsd();
        galleryVideo.togglePlay();
    }

    /**
     * Dispatches keyboard inputs to their proper handlers.
     * @param {Event} event - Keyboard input event.
     */
    function onInputCommand(event) {
        switch (event.detail.command) {
            case 'up':
            case 'down':
            case 'select':
            case 'menu':
            case 'info':
                showOsd();
                break;
            case 'play':
                play();
                break;
            case 'pause':
                pause();
                break;
            case 'playpause':
                playPause();
                break;
            default:
                break;
        }
    }

    /**
     * Constructs click event handler.
     * @param {function|null|undefined} callback - Click event handler.
     */
    function getClickHandler(callback) {
        return (e) => {
            showOsd();
            callback?.(e);
        };
    }

    /**
     * Shows the slideshow component.
     */
    self.show = function () {
        createElements(options);
    };

    /**
     * Hides the slideshow element.
     */
    self.hide = function () {
        if (dialog) {
            dialogHelper.close(dialog);
        }
    };
}
