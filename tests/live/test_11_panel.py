"""On computers the libraries are in a panel at the side. Phones have them in a menu."""
import unittest

from gallery import GalleryTest

STATE = """() => { const box = s => document.querySelector(s)?.getBoundingClientRect();
    return { panel: document.querySelector('.MuiDrawer-docked .MuiDrawer-paper')?.offsetWidth || 0, page: box('main').left, right: box('main').right, bar: box('header').left,
        chosen: [...document.querySelectorAll('.MuiDrawer-paper .Mui-selected')].map(e => e.textContent.trim()) }; }"""


class Panel(GalleryTest):
    user = 'panel'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.w.user('panel', ['big', 'small', 'films', 'shows'])

    def start(self, width=1366, phone=False):
        p = self.phone() if phone else self.desktop()
        if not phone:
            p.page.set_viewport_size({'width': width, 'height': 850})
        p.page.wait_for_timeout(1200)
        if not p.page.locator('.navPanelToggle').count():
            raise unittest.SkipTest('This version has no side panel')
        return p

    def link(self, p, label):
        return p.page.locator('.MuiDrawer-paper a', has_text=self.w.name(label)).locator('visible=true')

    def check(self, p, width):
        s = p.page.evaluate(STATE)
        self.assertEqual((s['panel'], s['page'], s['bar']), (width, width, width))
        self.assertLessEqual(s['right'], p.page.viewport_size['width'], 'The page is too wide')
        return s

    def test_1_open(self):
        """Desktop: the panel is open beside the page, and shows which library is open, also in its folders"""
        p = self.start()
        self.assertEqual(self.check(p, 256)['chosen'], ['Home'])
        server = p.page.evaluate('() => ApiClient.serverId()')
        for address, label in ((self.library('small'), 'small'), (self.library('films'), 'films'), (f"/list?parentId={self.w.id('Gallery')}&serverId={server}", 'big')):
            self.go(p, address)
            self.assertEqual(self.check(p, 256)['chosen'], [self.w.name(label)])
        self.link(p, 'shows').click()
        p.page.wait_for_function('i => location.hash.includes(i)', arg=self.w.libraries['shows'])

    def test_2_hide(self):
        """Desktop: the menu button hides the panel, and it stays hidden after loading the page again"""
        p = self.start()
        p.press('.navPanelToggle')
        p.page.wait_for_timeout(500)
        self.check(p, 0)
        p.page.reload()
        p.page.wait_for_selector('.card')
        p.page.wait_for_timeout(1200)
        self.check(p, 0)
        p.press('.navPanelToggle')
        p.page.wait_for_timeout(500)
        self.check(p, 256)

    def test_3_narrow(self):
        """Desktop: in a narrow window the panel is closed, and opens above the page"""
        p = self.start(1100)
        self.check(p, 0)
        self.assertEqual(self.link(p, 'small').count(), 0)
        p.press('.navPanelToggle')
        self.link(p, 'small').wait_for()
        self.check(p, 0)
        p.page.keyboard.press('Escape')
        self.link(p, 'small').wait_for(state='detached')

    def test_4_gallery(self):
        """Desktop: photos cover the panel"""
        p, photo = self.start(), self.w.id('Trip/IMG_1.jpg')
        self.go(p, self.library('small'), photo)
        self.tap(p, photo)
        self.assertTrue(self.is_shown(p, photo))
        self.assertTrue(p.page.evaluate("() => !!document.elementFromPoint(100, 400).closest('.slideshowDialog, .dialogContainer')"))

    def test_5_phone(self):
        """Phone: there is no panel beside the page, and the menu closes after a tap on a library"""
        p = self.start(phone=True)
        self.check(p, 0)
        p.press('.navPanelToggle')
        self.link(p, 'small').wait_for()
        p.page.wait_for_timeout(400)
        self.link(p, 'small').tap()
        p.page.wait_for_function('i => location.hash.includes(i)', arg=self.w.libraries['small'])
        p.page.wait_for_timeout(700)
        self.assertEqual(self.link(p, 'small').count(), 0, 'The menu is still open')

    def test_6_inner(self):
        """Desktop: a folder of a library inside another one shows the library that it was opened from, also after loading the page again"""
        p, sub = self.start(), self.w.id('Trip/Sub')
        # The same folder, from the inner library and from the outer one
        for label, address in (('small', self.library('small')), ('big', self.library('small').replace(self.w.libraries['small'], self.w.libraries['big']))):
            self.go(p, address)
            if label == 'big':
                self.tap(p, self.w.id('Trip'))
                p.page.wait_for_selector(f'.page:not(.hide) .card[data-id="{sub}"]')
                p.page.wait_for_timeout(900)
            self.tap(p, sub)
            p.page.wait_for_function('i => location.hash.includes(i)', arg=sub)
            p.page.wait_for_timeout(900)
            self.assertEqual(self.check(p, 256)['chosen'], [self.w.name(label)])
            p.page.reload()
            p.page.wait_for_selector('.page:not(.hide) .card')
            p.page.wait_for_timeout(1500)
            self.assertEqual(self.check(p, 256)['chosen'], [self.w.name(label)], 'After loading the page again')
