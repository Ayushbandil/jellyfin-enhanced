"""Every feature works the same in libraries, folders, tabs, search, favorites and playlists."""
import os
import zipfile

import world
from gallery import GalleryTest
from jellyfin import wait_for

BUTTONS = ['Play All', 'Shuffle', 'Download All', 'Upload', 'Filter', 'Sort', 'View settings']
ON_PAGE = '.page:not(.hide) :is(.card, .listItem)'


def on_top(title):
    # Folder pages add the chosen order to the name of the Sort button
    return f'.libraryToolbar button[title^="{title}" i], .page:not(.hide) .listToolbarButton[title^="{title}" i]'


class Everywhere(GalleryTest):
    user = 'everywhere'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        w = cls.w
        cls.me = w.user('everywhere', ['big', 'small', 'films', 'shows'], EnableContentUploading=True)
        w.user('everywhere-inner', ['small'])
        cls.filterer = w.user('filterer', ['big'])  # The filter is remembered
        cls.folder, cls.watched = w.id('Gallery'), w.id('Watched')
        cls.videos = [w.id('Gallery/gal ' + n) for n in ('2 short.mp4', '3 first.mp4', '4 second.mp4')]
        cls.photos = [w.id('Gallery/gal ' + n) for n in ('1 photo.jpg', '5 last.jpg')]
        for item in cls.videos:
            cls.me.ask('POST', f'/UserFavoriteItems/{item}', query={'userId': cls.me.id})

    def folder_page(self, p, folder):
        return f"/list?parentId={folder}&serverId={p.page.evaluate('() => ApiClient.serverId()')}"

    def counter(self, p):
        """The number of files in the gallery, once it is open."""
        p.page.wait_for_selector('.slideshowDialog .swiper-slide-active')
        p.page.wait_for_function("() => !document.querySelector('.galleryCurtain')")
        return p.page.locator('.slideshowCounter').inner_text()

    # Without the web pages

    def zip(self, user, item, **query):
        answer = user.get('/Items/Download/Zip', ids=item, **query)
        if answer.status != 200:
            return answer.status
        path = self.w.new_file('types.zip', 'text')
        with open(path, 'wb') as f:
            f.write(answer.body)
        with zipfile.ZipFile(path) as archive:
            return sorted(os.path.basename(n) for n in archive.namelist())

    def test_1_types(self):
        """A ZIP can have only the photos or only the videos of a folder, and keeps its access checks"""
        photos, videos = ['gal 1 photo.jpg', 'gal 5 last.jpg'], ['gal 2 short.mp4', 'gal 3 first.mp4', 'gal 4 second.mp4']
        self.assertEqual(self.zip(self.me, self.folder, mediaType='Photo'), photos)
        self.assertEqual(self.zip(self.me, self.folder, mediaType='Video'), videos)
        self.assertEqual(self.zip(self.me, self.folder), sorted(photos + videos))
        for kind, count in (('Photo', 2), ('Video', 3)):
            info = self.me.ask('POST', '/Items/Download/Zip/Info', form={'ids': self.folder, 'mediaType': kind})
            self.assertEqual(info['FileCount'], count)
            self.assertIn(self.zip(self.w.users['everywhere-inner'], self.folder, mediaType=kind), (403, 404))

    def test_2_library_numbers(self):
        """The number of a library is the number of files in it that the user can open"""
        views = {v['Id']: v.get('RecursiveItemCount') for v in self.me.ask('GET', '/UserViews', query={'userId': self.me.id, 'includeItemCounts': 'true'})['Items']}
        for label, library in self.w.libraries.items():
            self.assertEqual((label, views[library]), (label, len(self.me.items(parentId=library, recursive='true', filters='IsNotFolder'))))

    def test_3_favorite_folder(self):
        """A folder of videos stays a favorite after its first photo"""
        self.me.ask('POST', f"/UserFavoriteItems/{self.w.id('Becomes')}", query={'userId': self.me.id})
        self.w.put(os.path.join(self.w.source, 'photo.jpg'), os.path.join(self.w.master, 'Becomes', 'first photo.jpg'))
        self.w.refresh('big')
        self.assertTrue(wait_for(lambda: self.w.find('Becomes/first photo.jpg') and self.w.find('Becomes')['Type'] == 'PhotoAlbum', 60, 1), 'The photo is not listed')
        favorites = lambda: self.me.names(recursive='true', filters='IsFavorite', includeItemTypes='Folder,PhotoAlbum')
        self.assertTrue(wait_for(lambda: 'Becomes' in favorites(), 15), 'It is no favorite anymore')
        folder = self.me.ask('GET', f"/Items/{self.w.id('Becomes')}", query={'userId': self.me.id})
        self.assertTrue(folder['UserData']['IsFavorite'], 'Lists show it as a favorite, but the folder itself does not')

    # The web pages

    def check_buttons(self, p):
        found = {}
        for name, address in (('library', self.library('small')), ('folder', self.folder_page(p, self.folder))):
            self.go(p, address)
            found[name] = [t for t in BUTTONS if p.visible(on_top(t)).count() == 1]
        self.assertEqual(found, {'library': BUTTONS, 'folder': BUTTONS})

    def test_11_buttons(self):
        """Desktop: library and folder pages have the same buttons"""
        self.check_buttons(self.desktop())

    def test_31_phone_buttons(self):
        """Phone: library and folder pages have the same buttons"""
        self.check_buttons(self.phone())

    def check_play_all(self, p):
        files = len(self.me.items(parentId=self.w.libraries['small'], recursive='true', mediaTypes='Photo,Video'))
        for address, expected in ((self.library('small'), f'1 / {files}'), (self.folder_page(p, self.folder), '1 / 5'), (self.folder_page(p, self.watched), '')):
            for button in ('Play All', 'Shuffle'):
                self.go(p, address)
                p.press(on_top(button))
                self.assertEqual((address.split('?')[0], button, self.counter(p)), (address.split('?')[0], button, expected))
                self.close(p)

    def test_12_play_all(self):
        """Desktop: Play All and Shuffle show all photos and videos of a library or folder in the gallery"""
        self.check_play_all(self.desktop())

    def test_32_phone_play_all(self):
        """Phone: Play All and Shuffle show all photos and videos of a library or folder in the gallery"""
        self.check_play_all(self.phone())

    def test_13_video_folders(self):
        """Desktop: folders with only videos are on the Folders tab and in the search"""
        p = self.desktop()
        self.go(p, self.library('small').replace(self.w.libraries['small'], self.w.libraries['big']) + '&tab=2', self.watched)
        self.assertTrue(p.visible(f'.page:not(.hide) [data-id="{self.folder}"]').count(), 'A folder with photos is missing')
        self.go(p, '/search?query=Watched', self.watched)

    def test_14_tab_downloads(self):
        """Desktop: Download All on the tabs for photos and videos takes only what they show"""
        p = self.desktop()
        for tab, kind, ending in ((1, 'Photo', '.jpg'), (3, 'Video', '.mp4')):
            count = len(self.me.items(parentId=self.w.libraries['small'], recursive='true', mediaTypes=kind))
            self.go(p, self.library('small', tab))
            p.press(on_top('Download All'))
            self.assertRegex(p.question(), rf'\b{count} files?\b')
            p.choose('^Download$')
            download = p.wait_downloads(1)[0]
            with zipfile.ZipFile(download.path()) as archive:
                names = archive.namelist()
            self.assertEqual((len(names), {os.path.splitext(n)[1] for n in names}), (count, {ending}))
            p.downloads.clear()

    def check_filter(self, p):
        found, expected = {}, {}
        for name, tab, kinds in (('library', 0, 'Photo,Video'), ('photos', 1, 'Photo'), ('folders', 2, 'Photo,Video'), ('videos', 3, 'Video')):
            waiting = len(self.filterer.items(parentId=self.w.libraries['big'], recursive='true', filters='IsUnsynced', mediaTypes=kinds))
            self.go(p, f"/homevideos?topParentId={self.w.libraries['big']}&collectionType=homevideos&tab={tab}")
            p.press(on_top('Filter'))
            p.press(p.page.get_by_role('button', name='Filters', exact=True))
            p.press(p.page.get_by_label('Unsynced', exact=True))
            p.page.wait_for_timeout(1500)
            cards = p.page.locator('.page:not(.hide) .card')
            expected[name] = (waiting, waiting)
            found[name] = (cards.count(), p.page.locator('.page:not(.hide) .card:has(.unsyncedIndicator)').count())
        self.assertGreater(expected['photos'][0], 0)
        self.assertEqual(found, expected, 'Covers after filtering, and those that are marked as unsynced')

    def test_18_filter(self):
        """Desktop: the Unsynced filter works on every tab of a library, the one for folders too"""
        if not self.w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')
        self.check_filter(self.desktop('filterer'))

    def test_15_shows(self):
        """Desktop: shows have the number of their episodes, and keep it with a tick after watching"""
        p = self.desktop()
        show = self.me.items(parentId=self.w.libraries['shows'], recursive='true', includeItemTypes='Series')[0]['Id']
        for ticks in (0, 1):
            self.go(p, self.library('shows'), show)
            card = p.page.locator(f'.page:not(.hide) .card[data-id="{show}"]').first
            self.assertEqual((card.locator('.countIndicator').all_inner_texts(), card.locator('.playedIndicator').count()), (['1'], ticks))
            self.me.ask('POST', f'/UserPlayedItems/{show}', query={'userId': self.me.id})

    def check_lists(self, p):
        """In favorites and playlists, the gallery goes through what is on the page, not through the folder of the file."""
        video = self.videos[1]
        self.go(p, '/home?tab=1', video)
        self.tap(p, video)
        self.assertEqual(('favorites', self.counter(p)), ('favorites', '2 / 3'))
        self.close(p)
        self.go(p, f"/details?id={self.playlist()}&serverId={p.page.evaluate('() => ApiClient.serverId()')}", video)
        self.tap(p, video, 'row')
        self.assertEqual(('playlist', self.counter(p)), ('playlist', '2 / 3'))

    def playlist(self):
        """A playlist of videos. It is removed with the other test data too, in case this stops."""
        made = self.me.ask('POST', '/Playlists', json_body={'Name': f'{world.PREFIX}{self.w.run}-list', 'UserId': self.me.id, 'IsPublic': False,
                                                            'Ids': [self.videos[2], self.videos[1], self.videos[0]], 'MediaType': 'Video'})['Id']
        self.addCleanup(self.w.admin.request, 'DELETE', f'/Items/{made}')
        return made

    def test_16_lists(self):
        """Desktop: in favorites and playlists the gallery goes through what is on the page"""
        self.check_lists(self.desktop())

    def test_33_phone_lists(self):
        """Phone: in favorites and playlists the gallery goes through what is on the page"""
        self.check_lists(self.phone())

    def test_34_phone_menus(self):
        """Phone: every cover has its menu, on every page"""
        p, wrong = self.phone(), []
        for name, address in (('library', self.library('small')), ('folder', self.folder_page(p, self.folder)), ('favorites', '/home?tab=1'),
                              ('films', self.library('films')), ('shows', self.library('shows')), ('search', '/search?query=gal')):
            self.go(p, address)
            menus = p.page.evaluate("""s => [...document.querySelectorAll(s)].filter(c => c.offsetParent)
                .map(c => [...c.querySelectorAll('button[data-action="menu"]')].filter(b => b.offsetParent).length)""", ON_PAGE)
            if not menus or set(menus) != {1}:
                wrong.append((name, menus))
        self.assertEqual(wrong, [])

    def test_17_bars(self):
        """Desktop: photos and videos open with their buttons, which hide after a while"""
        p = self.desktop()
        for item in (self.photos[0], self.videos[0]):
            self.go(p, self.folder_page(p, self.folder), item)
            self.tap(p, item)
            self.assertTrue(self.is_shown(p, item))
            self.assertTrue(p.visible('.slideshowTopBar').count(), 'There are no buttons')
            p.page.wait_for_function("() => { const b = document.querySelector('.slideshowTopBar'); return b.classList.contains('hide') || getComputedStyle(b).opacity === '0'; }", timeout=10000)
            self.close(p)
