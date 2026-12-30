"""Smooth playback in the gallery: nearby videos are ready, jumps don't wait, and converted files don't stay behind."""
import http.client
import os
import re
import secrets
import time
import unittest
import urllib.parse

import world
from gallery import VIDEO, GalleryTest
from jellyfin import wait_for

SECOND = 10_000_000
PART = re.compile(r'/hls1/.*\.(ts|mp4)')
AT = """([s, time]) => { const v = document.querySelector(s); return v && !v.paused && !v.seeking && v.readyState > 2 && v.currentTime > time + 0.2 && v.currentTime < time + 6; }"""


def seconds_of(url):
    """How long the part of a converted video is."""
    return int(re.search(r'actualSegmentLengthTicks=(\d+)', url, re.I)[1]) / SECOND


class Conversion:
    """Asks the server for parts of a converted video, as a player does."""

    def __init__(self, client, item):
        self.client, self.item, self.session = client, item, secrets.token_hex(16)

    def part(self, number, length=3, give_up=None, **more):
        """Returns the status and the seconds it took. The status is None if the part did not come in time."""
        query = {'DeviceId': 'live-' + self.session, 'MediaSourceId': self.item, 'PlaySessionId': self.session, 'VideoCodec': 'h264', 'AudioCodec': 'aac',
                 'VideoBitrate': 9000000, 'MaxFramerate': 60, 'SegmentContainer': 'ts', 'SegmentLength': length, 'TranscodeReasons': 'VideoFramerateNotSupported',
                 'runtimeTicks': number * length * SECOND, 'actualSegmentLengthTicks': length * SECOND, **more}
        server, started = urllib.parse.urlsplit(self.client.url), time.monotonic()
        kind = http.client.HTTPSConnection if server.scheme == 'https' else http.client.HTTPConnection
        connection = kind(server.netloc, timeout=give_up or 120)
        try:
            connection.request('GET', f'{server.path}/videos/{self.item}/hls1/main/{number}.ts?{urllib.parse.urlencode(query)}',
                               headers={'Authorization': f'MediaBrowser Token="{self.client.token}"'})
            answer = connection.getresponse()
            answer.read()
            status = answer.status
        except TimeoutError:
            status = None
        finally:
            connection.close()
        return status, time.monotonic() - started

    def stop(self):
        self.client.request('DELETE', '/Videos/ActiveEncodings', query={'deviceId': 'live-' + self.session, 'playSessionId': self.session})


class Converting(unittest.TestCase):
    """What the server does, so this needs no browser."""

    @classmethod
    def setUpClass(cls):
        cls.w = world.W
        cls.viewer = cls.w.user('converting', ['big'])

    def convert(self, item):
        conversion = Conversion(self.viewer, item)
        self.addCleanup(conversion.stop)
        return conversion

    def test_11_given_up(self):
        """A part that is there already comes at once, although the player gave up waiting for a later one"""
        conversion = self.convert(self.w.id('Smooth/smooth 7 big.mp4'))
        self.assertEqual(conversion.part(0)[0], 200)
        if conversion.part(8, give_up=.4)[0]:
            self.skipTest('This computer converts too fast to notice a difference')
        status, seconds = conversion.part(0)
        self.assertEqual(status, 200)
        self.assertLess(seconds, 1, 'It waited for the part that nobody wants any more')

    def test_12_left_behind(self):
        """The files of a completely converted video are deleted after about two minutes, if the player disappeared"""
        folder = self.w.admin.ask('GET', '/System/Configuration/encoding').get('TranscodingTempPath') or self.w.admin.ask('GET', '/System/Info').get('TranscodingTempPath')
        if not folder or not os.path.isdir(folder):
            self.skipTest('The folder for converted videos can not be read here')
        conversion, before = self.convert(self.w.id('Smooth/smooth 1.mp4')), set(os.listdir(folder))
        self.assertEqual(conversion.part(0)[0], 200)
        self.assertEqual(conversion.part(5, actualSegmentLengthTicks=SECOND)[0], 200)
        mine = set(os.listdir(folder)) - before
        self.assertTrue(mine, 'There are no converted files')
        self.assertTrue(wait_for(lambda: not mine & set(os.listdir(folder)), 200, 3), f'{len(mine & set(os.listdir(folder)))} files are still there')


class Smooth(GalleryTest):
    user = 'smooth'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        w = cls.w
        w.user('smooth', ['big'])
        cls.folder = w.id('Smooth')
        cls.clips = [w.id(f'Smooth/smooth {n}.mp4') for n in range(1, 6)]
        cls.long = w.id('Smooth/smooth 6 long.mp4')

    def watch_parts(self, p):
        """The parts of converted videos that the page asks for, by item."""
        parts = []
        p.page.on('request', lambda r: parts.append(r.url) if PART.search(r.url) else None)
        return lambda item: [u for u in parts if item in u.replace('-', '')]

    def open_clip(self, p, item):
        p.open(self.folder)
        self.tap(p, item)
        self.assertTrue(self.is_shown(p, item), 'The gallery did not open')
        self.plays(p, item)

    def check_nearby(self, p):
        parts = self.watch_parts(p)
        _, before, current, after, second = self.clips
        self.open_clip(p, current)
        self.assertLessEqual(seconds_of(parts(current)[0]), 2, 'The first part is long, so the start takes longer')
        ready = lambda item: sum(map(seconds_of, parts(item)))
        wait_for(lambda: p.page.wait_for_timeout(250) or all(ready(i) >= 6 for i in (after, second, before)), 40, 0)
        p.page.wait_for_timeout(1500)
        self.assertEqual([round(ready(i)) for i in (after, second, before)], [6, 6, 6], 'Seconds that are ready of the next video, the one after it, and the one before')
        self.assertEqual(ready(self.clips[0]), 0, 'More is prepared than needed')
        loaded = {i: len(parts(i)) for i in (after, second)}
        # Two at once, faster than anything could be converted in between
        for _ in range(2):
            p.page.keyboard.press('ArrowRight')
            p.page.wait_for_timeout(400)
        started = time.monotonic()
        self.plays(p, second)
        self.assertLess(time.monotonic() - started, 2, 'The video after the next one took too many seconds to start')
        self.assertEqual(len(set(parts(second)[:loaded[second]])), loaded[second])
        self.assertFalse(set(parts(second)[loaded[second]:]) & set(parts(second)[:loaded[second]]), 'The prepared parts were loaded again')
        self.close(p)

    def test_21_nearby(self):
        """Desktop: the next two videos and the one before are ready, and going two ahead starts quickly"""
        self.check_nearby(self.desktop())

    def test_31_phone_nearby(self):
        """Phone: the next two videos and the one before are ready, and going two ahead starts quickly"""
        self.check_nearby(self.phone())

    def check_jumps(self, p):
        self.open_clip(p, self.long)
        # Right after the start, far ahead, and back to where it was
        for time_, limit in ((40, 12), (1, 5), (25, 12), (10, 12)):
            started = time.monotonic()
            p.page.evaluate('([s, time]) => { document.querySelector(s).currentTime = time; }', [VIDEO, time_])
            try:
                p.page.wait_for_function(AT, arg=[VIDEO, time_], timeout=30000)
            except Exception:
                self.fail(f'It does not go on after a jump to {time_} s')
            self.assertLess(time.monotonic() - started, limit, f'The jump to {time_} s took too many seconds')
        self.close(p)

    def test_22_jumps(self):
        """Desktop: the video goes on after jumps ahead and back"""
        self.check_jumps(self.desktop())

    def test_32_phone_jumps(self):
        """Phone: the video goes on after jumps ahead and back"""
        self.check_jumps(self.phone())
