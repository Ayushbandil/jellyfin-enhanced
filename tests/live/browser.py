"""A real browser for the tests: signed-in windows at desktop size and at phone size."""
import os
import re
import unittest

import world

try:
    from playwright.sync_api import TimeoutError as BrowserTimeout, sync_playwright
except ImportError:
    sync_playwright, BrowserTimeout = None, Exception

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
        self.downloads = []
        self.context.on('page', lambda page: page.on('download', self.downloads.append))  # Phones save several files from a page of their own
        self.page = self.context.new_page()
        self.page.set_default_timeout(20000)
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

    def start_download(self):
        self.press('.btnSelectionPanelOptions')
        self.page.wait_for_timeout(500)
        self.press(self.page.locator('.actionSheet [data-id="download"]'))

    def download_selection(self):
        self.start_download()
        self.page.wait_for_function("() => [...document.querySelectorAll('.dialog')].some(d => /ZIP/.test(d.innerText))")
        return self.question()

    def download_page(self, action):
        """The page that opens for saving several files, after the action."""
        with self.context.expect_page() as opened:
            action()
        opened.value.wait_for_load_state()
        return opened.value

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


class BrowserTest(unittest.TestCase):
    user = None  # The label of the test user who is signed in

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

    def desktop(self, label=None):
        return Page(self, label or self.user)

    def phone(self, label=None):
        return Page(self, label or self.user, True)
