"""What tests need to open photos and videos in the gallery, wherever they are shown."""
from browser import BrowserTest, BrowserTimeout

ACTIVE = '.slideshowDialog .swiper-slide-active'
VIDEO = ACTIVE + ' video.galleryVideo'
SHOWN = "i => document.querySelector('.slideshowDialog .swiper-slide-active')?.dataset.itemid === i && !document.querySelector('.galleryCurtain')"
PLAYS = """i => { const v = document.querySelector('.slideshowDialog .swiper-slide-active video.galleryVideo');
    return v && v.closest('.swiper-slide').dataset.itemid === i && !v.paused && v.currentTime > 0.2; }"""


class GalleryTest(BrowserTest):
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
