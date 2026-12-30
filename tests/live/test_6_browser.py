"""The web pages in a real browser: at desktop size, at phone size, and as the Android app shows them (simulated)."""
import os
import re
import unittest
import zipfile

import world
from jellyfin import Client, wait_for
from world import read, tree

try:
    from playwright.sync_api import TimeoutError as BrowserTimeout, sync_playwright
except ImportError:
    sync_playwright = None

# What the Android app adds to the page. It writes down what it is asked to open instead of doing it.
APP = '''window.opened = []; window.nativeDownloads = 0; window.NativeInterface = {};
window.NativeShell = { AppHost: { supports: () => true }, openUrl: u => window.opened.push(u), downloadFiles: () => { window.nativeDownloads++; } };'''
MENU = '.actionSheet button:visible, .dialog button:visible'


class Page:
    """One signed-in browser window."""

    def __init__(self, test, label, phone=False):
        self.w, self.label, self.phone = world.W, label, phone
        options = dict(test.playwright.devices['Pixel 7']) if phone else {'viewport': {'width': 1280, 'height': 850}}
        options.pop('default_browser_type', None)
        self.context = test.browser.new_context(**options, accept_downloads=True, storage_state=test.states.get(label), locale='en-US')
        test.addCleanup(self.context.close)
        self.page = self.context.new_page()
        self.page.set_default_timeout(20000)
        self.downloads = []
        self.page.on('download', self.downloads.append)
        self.page.goto(self.w.url + '/web/')
        if label not in test.states:
            self.sign_in()
        self.page.wait_for_selector('.card')
        test.states[label] = self.context.storage_state()

    def sign_in(self):
        self.page.wait_for_selector('#txtManualName', state='attached')
        self.page.wait_for_timeout(1000)
        if not self.page.locator('#txtManualName').is_visible():
            self.page.locator('.btnManual').click()
        self.page.fill('#txtManualName', self.w.users[self.label].user_name)
        self.page.fill('#txtManualPassword', self.w.passwords[self.label])
        self.page.keyboard.press('Enter')

    def open(self, item_id):
        server = self.page.evaluate('() => ApiClient.serverId()')
        self.page.goto(f'{self.w.url}/web/#/list?parentId={item_id}&serverId={server}')
        self.page.wait_for_selector('.page:not(.hide) .card')
        self.page.wait_for_timeout(1200)
        return self

    def become_app(self):
        self.page.evaluate('() => {' + APP + '}')
        return self

    def visible(self, selector):
        return self.page.locator(selector).locator('visible=true')

    def press(self, target):
        target = self.visible(target).first if isinstance(target, str) else target.first
        target.tap() if self.phone else target.click()

    def choose(self, text):
        """Presses a button in the open menu or question."""
        self.page.wait_for_timeout(500)
        self.press(self.page.locator(MENU).filter(has_text=re.compile(text)))

    def question(self):
        self.page.wait_for_selector('.dialog:visible, .actionSheet:visible')
        self.page.wait_for_timeout(700)
        return self.visible('.dialog').last.inner_text()

    def download_all(self):
        self.press('.page:not(.hide) .btnDownloadAll')
        return self.question()

    def photos(self):
        return self.visible('.page:not(.hide) .card[data-type="Photo"]')

    def select(self, count):
        """Selects the first photos and opens the download question."""
        first = self.photos().first
        if self.phone:
            first.dispatch_event('contextmenu')
        else:
            first.click(button='right')
            self.press(self.page.locator('.actionSheet [data-id="multiSelect"]'))
        self.page.wait_for_selector('.btnSelectionPanelOptions')
        self.page.wait_for_timeout(500)
        selected = int(self.page.locator('.itemSelectionCount').inner_text() or 0)
        for n in range(selected, count):
            self.press(self.photos().nth(n).locator('.itemSelectionPanel'))
        return int(self.page.locator('.itemSelectionCount').inner_text())

    def download_selection(self):
        self.press('.btnSelectionPanelOptions')
        self.page.wait_for_timeout(500)
        self.press(self.page.locator('.actionSheet [data-id="download"]'))
        self.page.wait_for_function("() => [...document.querySelectorAll('.dialog')].some(d => /ZIP/.test(d.innerText))")
        return self.question()

    def wait_downloads(self, count):
        for _ in range(100):
            if len(self.downloads) >= count:
                break
            self.page.wait_for_timeout(200)
        self.page.wait_for_timeout(1000)  # To see downloads that should not be there
        return self.downloads

    def pick(self, files, menu=None):
        """Presses Upload and chooses files."""
        with self.page.expect_file_chooser() as chooser:
            self.press('.page:not(.hide) .btnUpload')
            if menu:
                self.choose(menu)
        chooser.value.set_files(files)
        return chooser.value

    def wait_uploaded(self):
        self.page.wait_for_function(r"() => /uploaded(, \d+ failed)?$/.test(document.querySelector('.uploadTitle')?.textContent || '')", timeout=60000)
        return self.page.locator('.uploadTitle').inner_text()

    def rows(self):
        return self.page.locator('.uploadList').inner_text()


class Browser(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = w = world.W
        if not sync_playwright:
            raise unittest.SkipTest('Playwright is not installed. Run: python -m pip install playwright')
        cls.playwright = sync_playwright().start()
        cls.addClassCleanup(cls.playwright.stop)
        options = {'headless': not w.show_browser, 'args': ['--no-proxy-server']}
        if w.browser:
            options['executable_path'] = w.browser
        elif os.name == 'nt':
            options['channel'] = 'msedge'
        try:
            cls.browser = cls.playwright.chromium.launch(**options)
        except Exception as e:
            raise unittest.SkipTest('The browser did not start: ' + str(e).splitlines()[0])
        cls.addClassCleanup(cls.browser.close)
        cls.states = {}
        w.user('browser', ['big', 'films', 'shows'], EnableContentUploading=True)
        w.user('browser-inner', ['small'])
        cls.trip, cls.posters, cls.many, cls.target = (w.id(p) for p in ('Trip', 'Posters', 'Many', 'Browser'))

    def desktop(self, label='browser'):
        return Page(self, label)

    def phone(self, label='browser'):
        return Page(self, label, True)

    def zip_names(self, download):
        with zipfile.ZipFile(download.path()) as archive:
            return sorted(n for n in archive.namelist() if not n.startswith('_'))

    def uploaded(self, name):
        return os.path.join(self.w.upload_folder('browser'), os.path.basename(self.w.master), 'Browser', *name.split('/'))

    def need_uploads(self):
        if not self.w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')

    # Desktop

    def test_11_download_all(self):
        """Desktop: Download All shows the count, Cancel downloads nothing, Download gives one ZIP"""
        p = self.desktop().open(self.trip)
        text = p.download_all()
        self.assertRegex(text, r'6 files, .* one ZIP file')
        self.assertNotIn('separate', text)
        p.choose('^Cancel$')
        p.page.wait_for_timeout(1500)
        self.assertEqual(p.downloads, [])
        p.download_all()
        p.choose('^Download$')
        [download] = p.wait_downloads(1)
        self.assertEqual(self.zip_names(download), ['Trip/' + f for f in tree(os.path.join(self.w.master, 'Trip')) if not f.endswith('.txt')])

    def test_12_every_library(self):
        """Desktop: the page of every kind of library has Download All"""
        p = self.desktop()
        for label in ('big', 'films', 'shows'):
            p.page.goto(self.w.url + '/web/#/home')
            p.press(f'.card[data-id="{self.w.libraries[label]}"] a')
            button = p.visible('.btnDownloadAll, .libraryToolbar button[title="Download all"], button[title="Download All"]')
            try:
                button.first.wait_for()
            except BrowserTimeout:
                self.fail('No Download All in the library ' + label)

    def test_13_select(self):
        """Desktop: four selected photos come as one ZIP, with only one menu on the page, and leaving ends the selection"""
        p = self.desktop().open(self.many)
        self.assertEqual(p.select(4), 4)
        self.assertEqual(p.visible('.page:not(.hide) .btnDownloadAll').count(), 0, 'There are two menus')
        p.download_selection()
        p.choose('^Download$')
        [download] = p.wait_downloads(1)
        self.assertEqual(len(self.zip_names(download)), 4)
        p.select(2)
        p.open(self.trip)
        self.assertEqual(p.page.locator('.btnSelectionPanelOptions').count(), 0, 'The selection is still there')

    def test_14_select_60(self):
        """Desktop: 60 selected photos come as one ZIP"""
        p = self.desktop().open(self.many)
        self.assertEqual(p.select(60), 60)
        p.download_selection()
        p.choose('^Download$')
        [download] = p.wait_downloads(1)
        self.assertEqual(len(self.zip_names(download)), 60)

    def test_15_single(self):
        """Desktop: a single photo downloads from its menu, unchanged"""
        p = self.desktop().open(self.trip)
        p.visible(f'.page:not(.hide) .card[data-id="{self.w.id("Trip/IMG_10.jpg")}"]').first.click(button='right')
        p.page.wait_for_timeout(500)
        p.press(p.page.locator('.actionSheet [data-id="download"]'))
        [download] = p.wait_downloads(1)
        self.assertEqual((download.suggested_filename, read(download.path())), ('IMG_10.jpg', read(os.path.join(self.w.master, 'Trip', 'IMG_10.jpg'))))

    def test_16_inner_library(self):
        """Desktop: a folder in a library inside another one is not blank"""
        p = self.desktop('browser-inner').open(self.w.id('Trip/Sub'))
        self.assertEqual(p.photos().count(), 2)

    def test_21_upload(self):
        """Desktop: several files upload, repeats and wrong files are skipped with a reason"""
        self.need_uploads()
        p = self.desktop().open(self.target)
        good = [self.w.new_file(n, k) for n, k in (('desk photo.jpg', 'photo'), ('desk video.mp4', 'video'), ('desk iphone.HEIC', 'photo'))]
        p.pick(good + [self.w.new_file('desk.txt', 'text'), self.w.new_file('desk fake.jpg', 'text')], 'Upload files')
        self.assertEqual(p.wait_uploaded(), '3 uploaded, 1 failed')
        self.assertIn('not a readable JPG', p.rows())
        self.assertIn('TXT files', p.rows())
        for path in good:
            self.assertEqual(read(self.uploaded(os.path.basename(path))), read(path))
        self.assertTrue(self.wait_count(p, '.page:not(.hide) .unsyncedIndicator', 3), 'The new files are not on the page')
        p.press('.btnCloseUploads')
        p.pick(good[:1], 'Upload files')
        p.page.wait_for_timeout(2000)
        self.assertIn('Already in this folder', p.rows())

    def wait_count(self, p, selector, count):
        for _ in range(50):
            if p.visible(selector).count() >= count:
                return True
            p.page.wait_for_timeout(200)
        return False

    def test_22_upload_folder(self):
        """Desktop: a folder uploads with its subfolders"""
        self.need_uploads()
        p, folder = self.desktop().open(self.target), os.path.join(self.w.source, 'Desk Folder')
        for name in ('one.jpg', 'Day 1/two.jpg'):
            self.w.put(os.path.join(self.w.source, 'photo.jpg'), os.path.join(folder, *name.split('/')))
        p.pick(folder, 'Upload a folder')
        self.assertEqual(p.wait_uploaded(), '2 uploaded')
        self.assertEqual(tree(self.uploaded('Desk Folder')), ['Day 1/two.jpg', 'one.jpg'])

    def test_23_drop(self):
        """Desktop: photos can be dropped on the page"""
        self.need_uploads()
        p = self.desktop().open(self.target)
        data = list(read(self.w.new_file('dropped.jpg')))
        transfer = p.page.evaluate_handle("d => { const t = new DataTransfer(); t.items.add(new File([new Uint8Array(d)], 'dropped.jpg', { type: 'image/jpeg' })); return t; }", data)
        p.page.dispatch_event('body', 'dragenter', {'dataTransfer': transfer})
        self.assertTrue(p.page.locator('.uploadDropArea').is_visible())
        p.page.dispatch_event('body', 'drop', {'dataTransfer': transfer})
        self.assertEqual(p.wait_uploaded(), '1 uploaded')
        self.assertTrue(os.path.exists(self.uploaded('dropped.jpg')))

    def test_24_cancel(self):
        """Desktop: cancelling an upload leaves nothing on the server"""
        self.need_uploads()
        p, used = self.desktop().open(self.target), lambda: self.w.users['browser'].get(f'/Uploads/Folder/{self.target}').json['UsedBytes']
        before, session = used(), p.context.new_cdp_session(p.page)
        session.send('Network.enable')
        session.send('Network.emulateNetworkConditions', {'offline': False, 'latency': 0, 'downloadThroughput': -1, 'uploadThroughput': 4e6})
        p.pick([self.w.new_file('desk cancelled.mp4', 'video', megabytes=40)], 'Upload files')
        p.page.wait_for_timeout(2500)
        p.press('.uploadRow .btnCancelUpload')
        for _ in range(60):
            if used() == before:
                break
            p.page.wait_for_timeout(500)
        self.assertEqual(used(), before)
        self.assertFalse(os.path.exists(self.uploaded('desk cancelled.mp4')))

    def test_25_no_button(self):
        """Desktop: users without "Allow uploads" have no Upload button"""
        p = self.desktop('everything').open(self.target)
        self.assertEqual(p.visible('.btnUpload').count(), 0)
        self.assertEqual(p.visible('.page:not(.hide) .btnDownloadAll').count() > 0, True)

    # Keeping track of uploads

    def upload_one(self, p, name):
        p.pick([self.w.new_file(name)], None if p.phone else 'Upload files')
        self.assertEqual(p.wait_uploaded(), '1 uploaded')
        p.press('.btnCloseUploads')
        first = f'.page:not(.hide) .itemsContainer .card:first-child [aria-label="{name[:-4]}"]'
        try:
            p.page.wait_for_selector(first, state='attached')
        except BrowserTimeout:
            self.fail('The new file is not at the top')

    def first_ids(self, p):
        return p.page.evaluate("() => [...document.querySelectorAll('.page:not(.hide) .itemsContainer .card[data-id]')].map(c => c.dataset.id)")

    def slide(self, p):
        p.page.wait_for_selector('.slideshowDialog .swiper-slide-active')
        p.page.wait_for_timeout(900)
        return p.page.evaluate("() => document.querySelector('.swiper-slide-active').dataset.itemid")

    def check_tracking(self, p, name):
        p.open(self.target)
        self.upload_one(p, name + '.jpg')
        for unsynced_only in (False, True):
            if unsynced_only:
                self.toggle_filter(p)
                p.page.wait_for_function("() => { const c = [...document.querySelectorAll('.page:not(.hide) .itemsContainer .card')]; return c.length && c.every(i => i.querySelector('.unsyncedIndicator')); }")
                p.page.wait_for_timeout(500)
            ids = self.first_ids(p)
            box = p.visible('.page:not(.hide) .itemsContainer .card').first.bounding_box()
            (p.page.touchscreen.tap if p.phone else p.page.mouse.click)(box['x'] + box['width'] * .2, box['y'] + box['height'] * .4)
            self.assertEqual(self.slide(p), ids[0], 'The tapped file did not open')
            if len(ids) > 1 and unsynced_only:
                p.page.keyboard.press('ArrowRight')
                self.assertEqual(self.slide(p), ids[1], 'The next file is not the next one on the page')
            p.page.go_back()
            p.page.wait_for_selector('.slideshowDialog', state='detached')
            p.page.wait_for_timeout(500)
        self.toggle_filter(p)
        p.page.wait_for_function("() => [...document.querySelectorAll('.page:not(.hide) .itemsContainer .card')].some(i => !i.querySelector('.unsyncedIndicator'))")

    def toggle_filter(self, p):
        p.press('.page:not(.hide) .btnFilter')
        p.page.wait_for_timeout(600)
        p.press('label:has(.chkUnsynced)')
        p.page.wait_for_timeout(300)
        p.press('.dialog .btnCancel')
        p.page.wait_for_timeout(1000)

    def test_26_unsynced(self):
        """Desktop: a new upload is on top, the filter shows only uploads, and the gallery follows the page"""
        self.need_uploads()
        self.check_tracking(self.desktop(), 'desk tracked')

    def check_list(self, p):
        p.page.goto(self.w.url + '/web/#/unsynced')
        p.page.wait_for_selector('#unsyncedPage .unsyncedFile')
        text = p.page.locator('#unsyncedPage').inner_text()
        self.assertIn('Browser', text)
        self.assertNotIn(self.w.uploads, text)
        self.assertLessEqual(p.page.evaluate('() => document.documentElement.scrollWidth - innerWidth'), 0, 'The page is too wide')
        row = p.page.locator('#unsyncedPage .unsyncedFile[data-mediatype="Photo"]').first
        row.scroll_into_view_if_needed()
        p.press(row)
        self.assertEqual(self.slide(p), row.get_attribute('data-id'))

    def test_27_unsynced_page(self):
        """Desktop: the Unsynced page lists the files, and a click opens the gallery"""
        self.need_uploads()
        self.check_list(self.desktop())

    def test_28_folder_counts(self):
        """Desktop: folders show how many files are inside, with photos too"""
        p = self.desktop().open(self.w.libraries['big'])
        card = p.page.locator(f'.page:not(.hide) .card[data-id="{self.posters}"] .folderCountIndicator').first
        self.assertEqual(card.inner_text().strip(), str(len(self.w.users['everything'].items(parentId=self.posters))))

    # Phone

    def test_31_phone_folder(self):
        """Phone: a folder is offered as separate files first, or as one ZIP, and both work"""
        p = self.phone().open(self.posters)
        text = p.download_all()
        self.assertRegex(text, r'(?s)4 separate files.*One ZIP file')
        p.choose('separate files')
        self.assertEqual(sorted(d.suggested_filename for d in p.wait_downloads(4)), ['VID_1.mp4', 'VID_2.mp4', 'VID_3.mp4', 'photo.jpg'])
        p.downloads.clear()
        p.download_all()
        p.choose('One ZIP file')
        [download] = p.wait_downloads(1)
        self.assertEqual(len(self.zip_names(download)), 7)

    def test_32_phone_many(self):
        """Phone: more than 100 files are only offered as one ZIP"""
        text = self.phone().open(self.many).download_all()
        self.assertIn(f'{world.MANY} files', text)
        self.assertIn('one ZIP file', text)
        self.assertNotIn('separate', text)

    def test_33_phone_select(self):
        """Phone: a long press starts selecting, and the photos are saved as separate files"""
        p = self.phone().open(self.many)
        self.assertEqual(p.select(4), 4)
        p.download_selection()
        p.choose('separate files')
        self.assertEqual(len({d.suggested_filename for d in p.wait_downloads(4)}), 4)

    def test_34_phone_upload(self):
        """Phone: several photos and videos upload at once"""
        self.need_uploads()
        p = self.phone().open(self.target)
        files = [self.w.new_file(f'phone {n}.jpg') for n in range(8)] + [self.w.new_file('phone video.mp4', 'video')]
        self.assertTrue(p.pick(files).is_multiple())
        self.assertEqual(p.wait_uploaded(), '9 uploaded')
        for path in files:
            self.assertEqual(read(self.uploaded(os.path.basename(path))), read(path))

    def test_35_phone_unsynced(self):
        """Phone: a new upload is on top, the filter shows only uploads, and the gallery follows the page"""
        self.need_uploads()
        self.check_tracking(self.phone(), 'phone tracked')

    def test_36_phone_unsynced_page(self):
        """Phone: the Unsynced page lists the files, and a tap opens the gallery"""
        self.need_uploads()
        self.check_list(self.phone())

    # The Android app

    def test_41_app_download(self):
        """Android app (simulated): downloads are handed to the phone's browser, which saves every file"""
        p = self.phone().open(self.posters).become_app()
        p.download_all()
        p.choose('separate files')
        p.page.wait_for_function('() => window.opened.length')
        [address] = p.page.evaluate('() => window.opened.splice(0)')
        self.assertIn('/assets/download.html#', address)
        self.assertEqual(p.page.evaluate('() => window.nativeDownloads'), 0)
        page, downloads = p.context.new_page(), []
        page.on('download', downloads.append)
        page.goto(address)
        self.assertNotIn('token', page.url, 'The sign-in stays in the address')
        page.locator('#start').tap()
        for _ in range(50):
            if len(downloads) >= 4:
                break
            page.wait_for_timeout(200)
        self.assertEqual(sorted(d.suggested_filename for d in downloads), ['VID_1.mp4', 'VID_2.mp4', 'VID_3.mp4', 'photo.jpg'])
        p.download_all()
        p.choose('One ZIP file')
        p.page.wait_for_function('() => window.opened.length')
        [address] = p.page.evaluate('() => window.opened.splice(0)')
        answer = Client(self.w.url).get(address[len(self.w.url):])
        self.assertEqual((answer.status, answer.headers.get('Content-Type')), (200, 'application/zip'))

    def test_42_app_upload(self):
        """Android app (simulated): Upload offers the browser for several files, or one file in the app"""
        self.need_uploads()
        p = self.phone().open(self.target).become_app()
        p.press('.page:not(.hide) .btnUpload')
        p.choose('in your browser')
        p.page.wait_for_function('() => window.opened.length')
        self.assertIn(self.target, p.page.evaluate('() => window.opened.pop()'))
        self.assertFalse(p.pick(self.w.new_file('app.jpg'), 'One file').is_multiple())
        self.assertEqual(p.wait_uploaded(), '1 uploaded')
