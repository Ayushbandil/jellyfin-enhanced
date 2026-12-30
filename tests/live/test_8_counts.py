"""The number on a folder is everything inside, and it is the same number wherever the folder is shown."""
import os

import world
from browser import BrowserTest
from jellyfin import wait_for

INSIDE = {'Counted': 3, 'Counted/Below': 2, 'Counted/Below/Deeper': 1, 'Counted/Empty': 0, 'Many': world.MANY}


class Counts(BrowserTest):
    user = 'counts'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        cls.uploader = cls.w.user('counts', ['big'], EnableContentUploading=True)
        cls.counted, cls.many, cls.empty = (cls.w.id(f) for f in ('Counted', 'Many', 'Counted/Empty'))

    def count(self, path, label='counts'):
        user = self.w.users[label]
        return user.ask('GET', f'/Items/{self.w.id(path)}', query={'userId': user.id, 'fields': 'RecursiveItemCount'}).get('RecursiveItemCount')

    def test_1_numbers(self):
        """A folder counts the files in its subfolders too, and an empty one has 0"""
        self.assertEqual({f: self.count(f) for f in INSIDE}, INSIDE)
        listed = {i['Id']: i.get('RecursiveItemCount') for i in self.uploader.items(parentId=self.w.libraries['big'], fields='RecursiveItemCount')}
        self.assertEqual((listed[self.counted], listed[self.many]), (3, world.MANY))

    def places(self, p):
        """The library page and the folder page of the same library, which are made in different ways."""
        library = self.w.libraries['big']
        for address in (f'/homevideos?topParentId={library}&collectionType=homevideos', f"/list?parentId={library}&serverId={p.page.evaluate('() => ApiClient.serverId()')}"):
            p.page.goto(self.w.url + '/web/#/home')
            p.page.wait_for_timeout(700)
            p.page.goto(self.w.url + '/web/#' + address)
            p.page.wait_for_selector(f'.page:not(.hide) .card[data-id="{self.many}"]')
            p.page.wait_for_timeout(700)
            yield address.split('?')[0]

    def badge(self, p, item, kind='folderCountIndicator'):
        return p.page.locator(f'.page:not(.hide) .card[data-id="{item}"]').first.locator('.' + kind).all_inner_texts()

    def check_cards(self, p):
        for place in self.places(p):
            self.assertEqual((place, self.badge(p, self.counted), self.badge(p, self.many)), (place, ['3'], ['99+']))
        p.open(self.counted)
        self.assertEqual(self.badge(p, self.empty), ['0'])

    def test_2_desktop(self):
        """Desktop: library and folder pages show the same numbers, 0 for an empty folder and 99+ for many files"""
        self.check_cards(self.desktop())

    def test_3_phone(self):
        """Phone: library and folder pages show the same numbers, 0 for an empty folder and 99+ for many files"""
        self.check_cards(self.phone())

    def test_4_watched(self):
        """Desktop: a watched folder of videos keeps its number and gets a tick"""
        folder = self.w.id('Watched')  # Jellyfin has no watched mark for folders with photos
        self.uploader.ask('POST', f'/UserPlayedItems/{folder}', query={'userId': self.uploader.id})
        p = self.desktop()
        for place in self.places(p):
            self.assertEqual((place, self.badge(p, folder), len(self.badge(p, folder, 'playedIndicator'))), (place, ['1'], 1))

    def test_5_upload(self):
        """An upload that still waits is counted right away, in every folder above it"""
        if not self.w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')
        path = self.w.new_file('counted later.jpg')
        with open(path, 'rb') as f:
            data = f.read()
        state = self.uploader.ask('POST', '/Uploads', json_body={'FolderId': self.w.id('Counted/Below'), 'Name': os.path.basename(path), 'Size': len(data), 'LastModified': 0})
        self.uploader.ask('PATCH', f"/Uploads/{state['Id']}", query={'offset': 0}, data=data)
        self.uploader.ask('POST', f"/Uploads/Folder/{self.w.id('Counted/Below')}/Show")
        wait_for(lambda: self.count('Counted') == 4, 30)
        self.assertEqual({f: self.count(f) for f in ('Counted', 'Counted/Below', 'Counted/Below/Deeper')}, {'Counted': 4, 'Counted/Below': 3, 'Counted/Below/Deeper': 1})
