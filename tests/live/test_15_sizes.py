"""Downloading a single video in a smaller size: the server converts it first, and the page shows how far it is."""
import os
import re
import time
import unittest
import uuid

import world
from gallery import GalleryTest
from jellyfin import Client, wait_for
from world import RECORDED, read

ALL = ['original', '1080p60', '1080p30', '720p60', '720p30']
WINDOW = '.videoDownloadDialog'


class Sizes:
    """What the tests of the server and of the pages share."""

    def path(self, name):
        return os.path.join(self.w.master, 'Sizes', name)

    def item(self, name):
        return self.w.id('Sizes/' + name)

    def options(self, name, user):
        return user.ask('GET', f'/Items/{self.item(name)}/Download/Options')

    def call(self, method, name, size, user, part='', **options):
        return user.request(method, f'/Items/{self.item(name)}/Download/Converted{part}', {'size': size}, **options)

    def status(self, name, size, user):
        return self.call('GET', name, size, user, '/Status')

    @classmethod
    def forget_files(cls):
        """Converted files would stay for a day. Their names start with the id of the video, so only those of the test videos go."""
        ids = [i['Id'] for path, i in cls.w.listing().items() if path.startswith('Sizes/')]
        for name in cls.converted():
            if name.startswith(tuple(ids)):
                wait_for(lambda: cls.try_delete(os.path.join(cls.folder, name)), 20)

    @staticmethod
    def try_delete(path):
        try:
            os.remove(path)
        except FileNotFoundError:
            pass
        except OSError:
            return False  # Still in use
        return True

    @classmethod
    def use_folder(cls):
        cls.folder = os.path.join(cls.w.admin.ask('GET', '/System/Info')['CachePath'], 'video-downloads')
        cls.addClassCleanup(cls.forget_files)

    @classmethod
    def converted(cls):
        return os.listdir(cls.folder) if os.path.isdir(cls.folder) else []

    def check_video(self, path, size, name='size server.mp4'):
        """The file is a complete video with 30 pictures per second, with sound and its recording date."""
        text = self.w.ffmpeg.describe(path)
        self.assertRegex(text, rf'Video: h264.* {size}\b.* 30 fps')
        self.assertIn('Audio: aac', text)
        self.assertRegex(text, r'Duration: 00:00:0(2\.9|3\.[01])')
        self.assertIn('creation_time   : ' + RECORDED, text)
        data = read(path)
        self.assertLess(data.find(b'moov'), data.find(b'mdat'), 'It can only be played once it is complete')
        self.assertLess(len(data), os.path.getsize(self.path(name)))


class Converted(Sizes, unittest.TestCase):
    """What the server does, so this needs no browser."""

    @classmethod
    def setUpClass(cls):
        cls.w = world.W
        cls.user, cls.second = (cls.w.user(n, ['big']) for n in ('sizes', 'sizes-second'))
        cls.use_folder()

    def convert(self, name, size):
        """Waits for a converted video. Returns its size in bytes."""
        answer, progress = self.call('POST', name, size, self.user), []
        self.assertEqual(answer.status, 200, answer)

        def is_done():
            state = self.status(name, size, self.user).json
            progress.append(state['Progress'])
            return state if state['State'] not in ('Queued', 'Converting') else None
        state = wait_for(is_done, 180, .3)
        self.assertTrue(state, 'It takes more than three minutes')
        if state['State'] == 'NoSpace':
            self.skipTest('The server has too little free space to convert videos')
        self.assertEqual((state['State'], progress), ('Ready', sorted(progress)))
        return state['Size']

    def test_11_offered(self):
        """Only sizes that make a video smaller are offered, with the original first"""
        for name, sizes in (('size big.mp4', ALL), ('size server.mp4', ['original', '720p30']), ('size upright.mp4', ['original', '720p30']),
                            ('size tiny.mp4', ['original']), ('size photo.jpg', [])):
            self.assertEqual([o['Id'] for o in self.options(name, self.user)], sizes, name)
        original, smaller = self.options('size upright.mp4', self.user)
        size = os.path.getsize(self.path('size upright.mp4'))
        self.assertEqual(original, {'Id': 'original', 'Width': 720, 'Height': 1280, 'FrameRate': 60, 'Size': size})
        self.assertEqual((smaller['Width'], smaller['Height'], smaller['FrameRate']), (720, 1280, 30))
        self.assertLess(smaller['Size'], size)

    def test_12_file(self):
        """The converted file is complete, upright if the video is, has sound and the recording date, and can be resumed"""
        for name, size in (('size server.mp4', '1280x720'), ('size upright.mp4', '720x1280')):
            length = self.convert(name, '720p30')
            answer = self.call('GET', name, '720p30', self.user)
            self.assertEqual((answer.status, len(answer.body)), (200, length))
            self.assertIn(name[:-4] + ' 720p30.mp4', answer.headers['Content-Disposition'])
            path = self.w.new_file(name, 'text')
            with open(path, 'wb') as f:
                f.write(answer.body)
            self.check_video(path, size, name)
            part = self.call('GET', name, '720p30', self.user, headers={'Range': 'bytes=100-199'})
            self.assertEqual((part.status, part.body), (206, answer.body[100:200]))
            self.assertEqual(self.call('POST', name, '720p30', self.user).json['State'], 'Ready', 'It is converted again')
        # For the last test: the first file is more than a day old now
        for name in self.converted():
            if name.startswith(self.item('size server.mp4')):
                os.utime(os.path.join(self.folder, name), (time.time() - 90000,) * 2)

    def test_13_refused(self):
        """No converted file without signing in, access to the video or the permissions for it, and no other sizes"""
        calls = lambda name, size, user: [self.call('POST', name, size, user).status, self.status(name, size, user).status, self.call('GET', name, size, user).status]
        self.convert('size upright.mp4', '720p30')
        self.assertEqual(calls('size upright.mp4', '720p30', Client(self.w.url)), [401] * 3)
        for label, libraries, policy, status in (('sizes-other', ['films'], {}, 404), ('sizes-no-downloads', ['big'], {'EnableContentDownloading': False}, 403)):
            self.assertEqual(calls('size upright.mp4', '720p30', self.w.user(label, libraries, **policy)), [status] * 3, label)
        self.assertEqual(self.options('size upright.mp4', self.w.users['sizes-other']), [])
        cannot = self.w.user('sizes-no-converting', ['big'], EnableVideoPlaybackTranscoding=False)
        self.assertEqual([o['Id'] for o in self.options('size upright.mp4', cannot)], ['original'])
        self.assertEqual(self.call('POST', 'size upright.mp4', '720p30', cannot).status, 403)
        for name, size, status in (('size server.mp4', '4k', 400), ('size server.mp4', '1080p60', 400), ('size tiny.mp4', '720p30', 400), ('size photo.jpg', '720p30', 404)):
            self.assertEqual(self.call('POST', name, size, self.user).status, status, (name, size))
        self.assertEqual(self.user.request('POST', f'/Items/{uuid.uuid4()}/Download/Converted', {'size': '720p30'}).status, 404)

    def test_14_queue(self):
        """One video is converted at a time, at most three wait for one user, and cancelling stops it unless someone else waits for it"""
        name, sizes = 'size big.mp4', ALL[1:4]
        state = lambda size, user=self.user: (self.status(name, size, user).json or {}).get('State')
        for user in (self.user, self.second):
            for size in ALL[1:]:
                self.addCleanup(self.call, 'DELETE', name, size, user)
        for size in sizes:
            self.assertIn(self.call('POST', name, size, self.user).json['State'], ('Queued', 'Converting'))
        self.assertTrue(wait_for(lambda: 'Converting' in [state(s) for s in sizes], 60, .1))
        self.assertEqual(self.call('POST', name, ALL[4], self.user).status, 429)
        states = [state(s) for s in sizes]
        if 'Ready' in states:
            self.skipTest('This computer converts too fast to see the others wait')
        self.assertEqual(sorted(states), ['Converting', 'Queued', 'Queued'])
        running = sizes[states.index('Converting')]
        self.call('POST', name, running, self.second)
        for size in sizes:
            self.assertEqual(self.call('DELETE', name, size, self.user).status, 204)
        self.assertIn(state(running, self.second), ('Converting', 'Ready'), 'It stopped although someone else waits for it')
        self.assertEqual([state(s) for s in sizes if s != running], [None, None])
        if state(running, self.second) == 'Converting':
            self.call('DELETE', name, running, self.second)
            self.assertIsNone(state(running, self.second))
        parts = lambda: [n for n in self.converted() if n.startswith(self.item(name)) and n.endswith('.part')]
        self.assertTrue(wait_for(lambda: not parts(), 15), 'An unfinished file stays behind')

    def test_19_a_day_later(self):
        """Converted files are deleted after a day, and newer ones stay"""
        there = lambda name: any(n.startswith(self.item(name)) for n in self.converted())
        self.assertTrue(there('size upright.mp4'), 'The test before this one made no file')
        self.assertTrue(wait_for(lambda: not there('size server.mp4'), 80, 1), 'It is still there')
        self.assertTrue(there('size upright.mp4'))
        self.assertEqual(self.call('GET', 'size server.mp4', '720p30', self.user).status, 404)


class Window(Sizes, GalleryTest):
    user = 'sizes-browser'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.viewer = cls.w.user('sizes-browser', ['big'])
        cls.use_folder()

    def choices(self, p):
        """The sizes in the open window."""
        p.page.wait_for_selector('.actionSheet [data-id="original"]')
        p.page.wait_for_timeout(500)
        return p.visible('.actionSheet [data-id]').evaluate_all('l => l.map(e => e.dataset.id)')

    def pick_size(self, p, size):
        p.press(f'.actionSheet [data-id="{size}"]')

    def from_menu(self, p, name):
        """Presses Download in the three dots of a video."""
        card = p.visible(f'.page:not(.hide) .card[data-id="{self.item(name)}"]').first
        card.scroll_into_view_if_needed()
        card.locator('[data-action="menu"]').first.dispatch_event('click')
        p.page.wait_for_timeout(500)
        p.press('.actionSheet [data-id="download"]')

    def select(self, p, name):
        """Selects one video and presses Download."""
        if not p.visible('.btnSelectionPanelOptions').count():
            card = p.visible(f'.page:not(.hide) .card[data-id="{self.item(name)}"]').first
            card.scroll_into_view_if_needed()
            if p.phone:
                card.dispatch_event('contextmenu')
            else:
                card.click(button='right')
                p.press(p.page.locator('.actionSheet [data-id="multiSelect"]'))
            p.page.wait_for_selector('.btnSelectionPanelOptions')
            p.page.wait_for_timeout(500)
        p.start_download()

    def wait_file(self, p, count=1, seconds=120):
        for _ in range(seconds * 5):
            if len(p.downloads) >= count:
                break
            p.page.wait_for_timeout(200)
        p.page.wait_for_timeout(1000)
        self.assertEqual(len(p.downloads), count)
        return p.downloads[-1]

    def check(self, p, name):
        p.open(self.w.id('Sizes'))
        # Without a choice there is no window
        self.from_menu(p, 'size tiny.mp4')
        self.assertEqual(self.wait_file(p).suggested_filename, 'size tiny.mp4')
        # The original, from the three dots
        self.from_menu(p, name)
        self.assertEqual(self.choices(p), ['original', '720p30'])
        self.assertRegex(p.visible('.actionSheet').last.inner_text(), r'(?s)Original, 720p 60.*720p 30.*about \d')
        self.pick_size(p, 'original')
        download = self.wait_file(p, 2)
        self.assertEqual((download.suggested_filename, os.path.getsize(download.path())), (name, os.path.getsize(self.path(name))))
        # Smaller, from the gallery
        self.tap(p, self.item(name))
        self.plays(p, self.item(name))
        p.page.wait_for_timeout(500)
        if not p.visible('.slideshowTopBar .btnDownload').count():
            size = p.page.viewport_size
            p.page.touchscreen.tap(size['width'] / 2, size['height'] * .35) if p.phone else p.page.mouse.move(size['width'] / 2, 300)
        p.press('.slideshowTopBar .btnDownload')
        self.assertEqual(self.choices(p), ['original', '720p30'])
        # The video behind the window stands still until the file is there, and then goes on
        video = lambda: p.page.evaluate("() => (v => [v.paused, v.currentTime])(document.querySelector('.slideshowDialog video'))")
        before = video()
        self.assertTrue(before[0], 'The video plays on behind the window')
        self.pick_size(p, '720p30')
        p.page.wait_for_selector(WINDOW)
        self.assertEqual(video(), before)
        download = self.wait_file(p, 3)
        self.assertFalse(video()[0], 'The video stays paused')
        self.assertEqual(download.suggested_filename, name[:-4] + ' 720p30.mp4')
        self.check_video(download.path(), '1280x720', name)
        self.assertEqual(p.visible(WINDOW).count(), 0)

    def check_cancel(self, p, size):
        name = 'size big.mp4'
        self.addCleanup(self.call, 'DELETE', name, size, self.viewer)
        p.open(self.w.id('Sizes'))
        self.select(p, name)
        self.assertEqual(self.choices(p), ALL)
        self.assertIn('4K 120', p.visible('.actionSheet').last.inner_text())
        self.pick_size(p, size)
        p.page.wait_for_function(r"() => /\d%/.test(document.querySelector('.videoDownloadText')?.textContent)", timeout=60000)
        p.press('.videoDownloadCancel')
        p.page.wait_for_selector(WINDOW, state='detached')
        self.assertTrue(wait_for(lambda: self.status(name, size, self.viewer).status == 404, 10), 'The server goes on')
        p.page.wait_for_timeout(1000)
        self.assertEqual(p.downloads, [])
        self.assertTrue(p.visible('.btnSelectionPanelOptions').count(), 'The selection is gone')

    def test_21_desktop(self):
        """Desktop: Download on a video offers its sizes, and saves the original or the smaller file by itself"""
        self.check(self.desktop(), 'size desktop.mp4')

    def test_22_desktop_cancel(self):
        """Desktop: one selected video shows its sizes and the progress, and Cancel stops the server and keeps the selection"""
        self.check_cancel(self.desktop(), '1080p30')

    def test_31_phone(self):
        """Phone: Download on a video offers its sizes, and saves the original or the smaller file by itself"""
        self.check(self.phone(), 'size phone.mp4')

    def test_32_phone_cancel(self):
        """Phone: one selected video shows its sizes and the progress, and Cancel stops the server and keeps the selection"""
        self.check_cancel(self.phone(), '720p60')

    def test_33_background(self):
        """Phone: a smaller file is saved although the page is in the background, where animations stand still"""
        p = self.phone().open(self.w.id('Sizes'))
        self.from_menu(p, 'size background.mp4')
        self.choices(p)
        self.pick_size(p, '720p30')
        p.page.wait_for_selector(WINDOW)
        p.page.add_style_tag(content=WINDOW + ' { animation-play-state: paused !important; }')
        self.assertEqual(self.wait_file(p, seconds=40).suggested_filename, 'size background 720p30.mp4')

    def test_34_missing(self):
        """Phone: a video that is not on the disk right now is explained, instead of offering its sizes"""
        p = self.phone().open(self.w.id('Sizes'))
        item = self.item('size gone.mp4')
        os.remove(self.path('size gone.mp4'))
        card = p.visible(f'.page:not(.hide) .card[data-id="{item}"]').first
        card.locator('[data-action="menu"]').first.dispatch_event('click')
        p.page.wait_for_timeout(500)
        p.press('.actionSheet [data-id="download"]')
        self.assertIn('drive', p.question())
        self.assertEqual((p.visible('.actionSheet [data-id="original"]').count(), p.downloads), (0, []))

    def test_41_app(self):
        """Android app (simulated): the phone's browser gets the address of the smaller file once it is ready"""
        p = self.phone().open(self.w.id('Sizes')).become_app()
        self.from_menu(p, 'size app.mp4')
        self.choices(p)
        self.assertEqual(p.page.evaluate('() => window.opened'), [])
        self.pick_size(p, '720p30')
        p.page.wait_for_function('() => window.opened.length', timeout=120000)
        p.page.wait_for_timeout(500)
        [address] = p.page.evaluate('() => window.opened')
        # As another program, which is not signed in
        answer = Client(self.w.url).get(address[len(self.w.url):])
        self.assertEqual(answer.status, 200)
        path = self.w.new_file('app.mp4', 'text')
        with open(path, 'wb') as f:
            f.write(answer.body)
        self.check_video(path, '1280x720', 'size app.mp4')
        self.assertEqual((p.page.evaluate('() => window.nativeDownloads'), p.downloads), (0, []))
