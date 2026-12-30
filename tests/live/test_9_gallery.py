"""The gallery: one tap on a photo or home video opens it, wherever it is shown, and the next video is ready before it is needed."""
import json
import os
import re

from browser import BrowserTest, BrowserTimeout
from world import read

ACTIVE = '.slideshowDialog .swiper-slide-active'
VIDEO = ACTIVE + ' video.galleryVideo'
SHOWN = "i => document.querySelector('.slideshowDialog .swiper-slide-active')?.dataset.itemid === i && !document.querySelector('.galleryCurtain')"
PLAYS = """i => { const v = document.querySelector('.slideshowDialog .swiper-slide-active video.galleryVideo');
    return v && v.closest('.swiper-slide').dataset.itemid === i && !v.paused && v.currentTime > 0.2; }"""
# Written down on every picture that the browser draws: the size and place of the photo, the place of the waiting ring, and the video
WATCH = """() => { window.seen = []; const look = () => {
    const image = [...document.querySelectorAll('.galleryCurtain > img, .swiper-slide-active img')].find(i => i.naturalWidth);
    const ring = document.querySelector('.galleryCurtain .galleryRing, .slideshowDialog .galleryRing:not(.hide)');
    const video = document.querySelector('video.galleryVideo');
    if (image) {
        const b = image.getBoundingClientRect(), scale = Math.min(b.width / i(image).w, b.height / i(image).h), r = ring?.getBoundingClientRect();
        window.seen.push({ picture: [i(image).w * scale, b.top + b.height / 2].map(Math.round), ring: r ? [r.left, r.top].map(Math.round) : null,
            emptyVideo: !!video?.isConnected && getComputedStyle(video).opacity === '1' && !(video.currentTime >= 0 && video.readyState >= 2) });
    }
    requestAnimationFrame(look); };
    const i = e => ({ w: e.naturalWidth, h: e.naturalHeight }); look(); }"""


class Gallery(BrowserTest):
    user = 'gallery'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        w = cls.w
        w.user('gallery', ['big', 'small', 'films', 'shows'])
        cls.folder = w.id('Gallery')
        cls.photo, cls.short, cls.first, cls.second, cls.last = (w.id('Gallery/gal ' + n) for n in ('1 photo.jpg', '2 short.mp4', '3 first.mp4', '4 second.mp4', '5 last.jpg'))
        cls.trip_photo, cls.trip_video = w.id('Trip/IMG_1.jpg'), w.id('Trip/clip.mp4')
        # The settings of a page belong to the user, so the tests that change them have their own
        for label in ('gallery-desktop', 'gallery-phone'):
            user = w.user(label, ['big', 'small', 'films', 'shows'])
            for item in (cls.photo, cls.short):
                user.ask('POST', f'/UserFavoriteItems/{item}', query={'userId': user.id})

    # Getting around

    def go(self, p, address, item=None):
        p.page.goto(self.w.url + '/web/#/home')
        p.page.wait_for_timeout(700)
        p.page.goto(self.w.url + '/web/#' + address)
        p.visible(f'.page:not(.hide) :is(.card, .listItem)[data-id="{item}"]' if item else '.page:not(.hide) .card').first.wait_for()
        p.page.wait_for_timeout(900)

    def library(self, label, tab=None):
        kind = {'small': 'homevideos', 'films': 'movies', 'shows': 'tvshows'}[label]
        return f"/{ {'shows': 'tv'}.get(label, kind) }?topParentId={self.w.libraries[label]}&collectionType={kind}" + (f'&tab={tab}' if tab is not None else '')

    def tap(self, p, item, part='picture'):
        """One tap or click on a card or a row, as people do it: on the screen, on whatever is on top there."""
        if part == 'name':
            target = p.visible(f'.page:not(.hide) .card[data-id="{item}"] .cardText').first
        elif part == 'row':
            target = p.visible(f'.page:not(.hide) .listItem[data-id="{item}"]').first
        else:
            target = p.visible(f'.page:not(.hide) .card[data-id="{item}"] .cardScalable').first
        target.scroll_into_view_if_needed()
        p.page.wait_for_timeout(300)
        box = target.bounding_box()
        x, y = box['x'] + box['width'] * (.5 if part == 'name' else .25), box['y'] + box['height'] * (.5 if part != 'picture' else .3)
        if p.phone:
            p.page.touchscreen.tap(x, y)
        else:
            p.page.mouse.move(x, y)  # The buttons on the card appear now
            p.page.wait_for_timeout(300)
            p.page.mouse.click(x, y)

    def is_shown(self, p, item, seconds=9):
        try:
            p.page.wait_for_function(SHOWN, arg=item, timeout=seconds * 1000)
            return True
        except BrowserTimeout:
            return False

    def plays(self, p, item, seconds=30):
        try:
            p.page.wait_for_function(PLAYS, arg=item, timeout=seconds * 1000)
        except BrowserTimeout:
            state = p.page.evaluate("s => { const v = document.querySelector(s); return v ? [v.currentTime, v.paused, v.error?.message] : 'no video'; }", VIDEO)
            self.fail(f"The video does not play: {state} {p.page.locator('.galleryVideoMessage').all_inner_texts()}")

    def close(self, p):
        p.page.go_back()
        p.page.wait_for_selector('.slideshowDialog', state='detached')
        p.page.wait_for_timeout(600)

    def controls(self, p):
        """Shows the buttons of a video, which hide after a while."""
        if not p.visible('.galleryVideoControls').count():
            size = p.page.viewport_size
            p.page.touchscreen.tap(size['width'] / 2, size['height'] * .35) if p.phone else p.page.mouse.move(size['width'] / 2 + p.page.evaluate('() => Math.random() * 80'), 300)
            p.page.wait_for_timeout(500)

    def list_view(self, p, folder):
        """Changes a folder page to rows, with its settings."""
        self.go(p, f'/list?parentId={folder}&serverId=' + p.page.evaluate('() => ApiClient.serverId()'))
        p.press('.page:not(.hide) .btnViewSettings')
        p.page.wait_for_selector('.selectImageType', state='attached')
        p.page.select_option('.selectImageType', 'list', force=True)  # Phones have a menu of their own on top of it
        p.page.wait_for_timeout(300)
        p.press('.dialog .btnCancel')
        p.page.wait_for_selector(f'.page:not(.hide) .listItem[data-id="{self.photo}"]')
        p.page.wait_for_timeout(900)

    # One tap

    def check_places(self, p):
        """Taps a photo and a video in every kind of view, and lists the ones where the gallery does not open."""
        server, wrong = p.page.evaluate('() => ApiClient.serverId()'), []
        folder = f'/list?parentId={self.folder}&serverId={server}'

        def check(place, item, part='picture'):
            self.tap(p, item, part)
            if self.is_shown(p, item):
                self.close(p)
            else:
                wrong.append(place + (': opened the info page' if '/details' in p.page.url else ': the gallery did not open'))
                p.page.goto(self.w.url + '/web/#/home')

        for kind, trip, item in (('photo', self.trip_photo, self.photo), ('video', self.trip_video, self.short)):
            for part in ('picture', 'name'):
                self.go(p, self.library('small'), trip)
                check(f'{kind} in a library, {part}', trip, part)
            self.go(p, folder, item)
            check(f'{kind} in a folder', item)
            self.go(p, self.library('small', 1 if kind == 'photo' else 3), trip)
            check(f'{kind} on the {kind}s tab of a library', trip)
            self.go(p, '/search?query=gal%20' + ('1' if kind == 'photo' else '2'), item)
            check(f'{kind} in search', item)
            self.go(p, '/home?tab=1', item)
            check(f'{kind} in favorites', item)
        p.page.goto(self.w.url + '/web/#/home')
        p.page.wait_for_timeout(2500)
        for kind in ('Photo', 'Video'):
            cards = p.visible(f'.page:not(.hide) .card[data-type="{kind}"]')
            if cards.count():
                check(f'{kind.lower()} on the home page', cards.first.get_attribute('data-id'))
                p.page.wait_for_timeout(1500)
        self.list_view(p, self.folder)
        for kind, item in (('photo', self.photo), ('video', self.short)):
            self.go(p, folder, item)
            check(f'{kind} in a folder with rows', item, 'row')
        self.library_rows(p)
        for kind, item in (('photo', self.trip_photo), ('video', self.trip_video)):
            self.go(p, self.library('small'), item)
            check(f'{kind} in a library with rows', item, 'row')
        self.assertEqual(wrong, [])

    def library_rows(self, p):
        settings = {'ShowTitle': True, 'ShowYear': True, 'ViewMode': 'list', 'ImageType': 'Primary', 'CardLayout': False,
                    'SortBy': ['IsFolder', 'SortName'], 'SortOrder': 'Ascending', 'StartIndex': 0}
        p.page.evaluate("([id, value]) => { for (const i of [id, id.replace(/^(.{8})(.{4})(.{4})(.{4})/, '$1-$2-$3-$4-')]) localStorage.setItem('folders - ' + i, value); }",
                        [self.w.libraries['small'], json.dumps(settings)])
        p.page.reload()
        p.page.wait_for_timeout(2500)

    def test_11_places(self):
        """Desktop: one click opens a photo or video in the gallery, in every kind of view"""
        self.check_places(self.desktop('gallery-desktop'))

    def test_31_phone_places(self):
        """Phone: one tap opens a photo or video in the gallery, in every kind of view"""
        self.check_places(self.phone('gallery-phone'))

    def check_films(self, p):
        for label, kind in (('films', 'Movie'), ('shows', 'Series')):
            self.go(p, self.library(label))
            card = p.visible(f'.page:not(.hide) .card[data-type="{kind}"]').first
            self.tap(p, card.get_attribute('data-id'))
            p.page.wait_for_function("() => location.hash.includes('/details')")
            self.assertEqual(p.page.locator('.slideshowDialog').count(), 0)

    def test_12_films(self):
        """Desktop: films and shows still open their info page"""
        self.check_films(self.desktop())

    def test_32_phone_films(self):
        """Phone: films and shows still open their info page"""
        self.check_films(self.phone())

    # Watching

    def open_item(self, p, item):
        p.open(self.folder)
        self.tap(p, item)
        self.assertTrue(self.is_shown(p, item), 'The gallery did not open')
        return p

    def swipe(self, p, back=False):
        session, y = p.context.new_cdp_session(p.page), p.page.viewport_size['height'] * .35
        start, step = (60, 35) if back else (350, -35)
        session.send('Input.dispatchTouchEvent', {'type': 'touchStart', 'touchPoints': [{'x': start, 'y': y}]})
        for n in range(1, 9):
            session.send('Input.dispatchTouchEvent', {'type': 'touchMove', 'touchPoints': [{'x': start + n * step, 'y': y}]})
            p.page.wait_for_timeout(16)
        session.send('Input.dispatchTouchEvent', {'type': 'touchEnd', 'touchPoints': []})

    def forward(self, p, back=False):
        self.swipe(p, back) if p.phone else p.page.keyboard.press('ArrowLeft' if back else 'ArrowRight')

    def settle(self, p):
        p.page.wait_for_timeout(600)  # Until the slide stands still

    def check_order(self, p):
        self.open_item(p, self.photo)
        self.assertEqual(p.page.locator('.slideshowCounter').inner_text(), '1 / 5')
        for item in (self.short, self.first, self.second, self.last):
            self.settle(p)
            self.forward(p)
            self.assertTrue(self.is_shown(p, item), 'The next one is not the next one on the page')
        self.settle(p)
        self.assertFalse(p.page.evaluate("() => [...document.querySelectorAll('video')].some(v => !v.paused)"), 'A video goes on behind a photo')
        self.forward(p, back=True)
        self.assertTrue(self.is_shown(p, self.second))
        self.close(p)
        self.assertIn('/list', p.page.url)

    def test_13_order(self):
        """Desktop: the arrow keys go through photos and videos in the order of the page, and back returns to it"""
        self.check_order(self.desktop())

    def test_33_phone_swipe(self):
        """Phone: swiping goes through photos and videos in the order of the page, and back returns to it"""
        self.check_order(self.phone())

    def check_next(self, p):
        requests = []
        p.page.on('request', lambda r: requests.append(r.method + ' ' + r.url))
        parts = lambda item: [r for r in requests if re.search(r'/hls1/.*\.(ts|mp4)', r) and item in r.replace('-', '')]
        self.open_item(p, self.first)
        self.plays(p, self.first)
        for _ in range(60):
            if len(parts(self.second)) >= 2:
                break
            p.page.wait_for_timeout(250)
        p.page.wait_for_timeout(1500)
        ready = parts(self.second)
        self.assertEqual(len(ready), 2, 'The first two parts of the next video should be ready, and no more')
        # Measured in the page, from the swipe to the first moment that plays
        p.page.evaluate("""i => { const start = performance.now(); window.waited = null; const look = () => { const v = document.querySelector('.slideshowDialog .swiper-slide-active video.galleryVideo');
            if (v && v.closest('.swiper-slide').dataset.itemid === i && !v.paused && v.currentTime > 0.05) window.waited = performance.now() - start; else requestAnimationFrame(look); }; look(); }""", self.second)
        self.forward(p)
        self.plays(p, self.second)
        self.assertLess(p.page.evaluate('() => window.waited') / 1000, 2.5, 'The next video took too many seconds to start')
        p.page.wait_for_function('s => document.querySelector(s)?.currentTime > 7', arg=VIDEO, timeout=30000)
        self.assertEqual(sum(parts(self.second).count(r) for r in ready), 2, 'The prepared parts were loaded again')
        self.close(p)
        p.page.wait_for_timeout(1000)
        self.assertTrue(any(r.startswith('DELETE') and 'ActiveEncodings' in r for r in requests), 'The server goes on converting')

    def test_14_next(self):
        """Desktop: the next video is ready before it is needed, starts quickly, and goes on after the prepared part"""
        self.check_next(self.desktop())

    def test_34_phone_next(self):
        """Phone: the next video is ready before it is needed, starts quickly, and goes on after the prepared part"""
        self.check_next(self.phone())

    def test_15_play_on(self):
        """Desktop: the next one follows when a video ends, and the switch turns that off"""
        p = self.open_item(self.desktop(), self.short)
        self.plays(p, self.first)
        self.close(p)
        self.open_item(p, self.short)
        self.controls(p)
        p.press('.btnGalleryAutoNext')
        self.assertEqual(p.page.locator('.btnGalleryAutoNext').get_attribute('aria-checked'), 'false')
        p.page.wait_for_timeout(5000)
        self.assertTrue(self.is_shown(p, self.short, 1), 'It went on although this is turned off')
        self.assertTrue(p.page.evaluate('s => document.querySelector(s).paused', VIDEO))

    def test_35_waiting(self):
        """Phone: while a video loads, its picture stays in place with one ring, and no empty video shows"""
        p = self.phone().open(self.folder)
        session = p.context.new_cdp_session(p.page)
        session.send('Network.enable')
        session.send('Network.emulateNetworkConditions', {'offline': False, 'latency': 500, 'downloadThroughput': -1, 'uploadThroughput': -1})
        p.page.evaluate(WATCH)
        self.tap(p, self.first)
        self.plays(p, self.first)
        seen = p.page.evaluate('() => window.seen')
        self.assertTrue(seen, 'There was no picture while loading')
        for n in (0, 1):
            places = {s['picture'][n] for s in seen}
            self.assertLessEqual(max(places) - min(places), 3, 'The picture jumps')
        self.assertEqual(len({str(s['ring']) for s in seen if s['ring']}), 1, 'There should be one ring, in one place')
        self.assertFalse(any(s['emptyVideo'] for s in seen), 'An empty video shows')

    # Buttons

    def check_buttons(self, p):
        self.open_item(p, self.first)
        self.plays(p, self.first)
        self.controls(p)
        p.press('.btnGalleryQuality')
        p.page.wait_for_timeout(500)
        choices = p.page.locator('.actionSheet [data-id]').evaluate_all('l => l.map(e => e.dataset.id)')
        self.assertEqual(choices, ['auto', '1080p60', '1080p30', '720p30', 'original'])
        with p.page.expect_request(lambda r: 'stream.mp4' in r.url and 'static=true' in r.url.lower()):
            p.press('.actionSheet [data-id="original"]')
        self.plays(p, self.first)
        self.controls(p)
        p.press('.slideshowTopBar .btnDownload')
        [download] = p.wait_downloads(1)
        self.assertEqual(download.suggested_filename, 'gal 3 first.mp4')
        self.assertEqual(read(download.path()), read(os.path.join(self.w.master, 'Gallery', 'gal 3 first.mp4')))
        self.controls(p)
        p.press('.btnSlideshowInfo')
        p.page.wait_for_function("() => location.hash.includes('/details')")
        self.assertIn(self.first, p.page.url)

    def test_16_buttons(self):
        """Desktop: the qualities, the download of the original file, and the info page"""
        p = self.desktop()
        self.check_buttons(p)
        self.assertEqual(p.page.locator('.btnGalleryVlc').count(), 0)

    def test_36_phone_buttons(self):
        """Phone: the qualities, the download of the original file, and the info page"""
        self.check_buttons(self.phone())

    def test_41_vlc(self):
        """Android app (simulated): "Open in VLC" hands over the video at its position, and the gallery stops playing"""
        p = self.phone()
        p.page.evaluate('() => { window.handed = []; window.ExternalPlayer = { isEnabled: () => false, initPlayer: a => window.handed.push(JSON.parse(a)) }; }')
        # Another address would load the page again without the player
        p.page.evaluate("([i, s]) => { location.hash = `/list?parentId=${i}&serverId=${s}`; }", [self.folder, p.page.evaluate('() => ApiClient.serverId()')])
        p.page.wait_for_selector(f'.page:not(.hide) .card[data-id="{self.first}"]')
        p.page.wait_for_timeout(900)
        self.tap(p, self.first)
        self.plays(p, self.first)
        p.page.wait_for_function('s => document.querySelector(s).currentTime > 2', arg=VIDEO)
        self.controls(p)
        p.press('.btnGalleryVlc')
        [video] = p.page.evaluate('() => window.handed')
        self.assertEqual(video['ids'], [self.first])
        self.assertGreater(video['startPositionTicks'], 1.9e7)
        p.page.wait_for_timeout(500)
        self.assertFalse(p.page.evaluate("() => [...document.querySelectorAll('video')].some(v => v.src && !v.paused)"), 'It plays twice')
