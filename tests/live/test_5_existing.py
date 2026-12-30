"""The libraries that the server already has, whatever they are. A new test user looks at them and changes nothing.

The only thing that is added is one uploaded photo, which waits in the uploads folder and is deleted again.
"""
import io
import os
import unittest
import zipfile

import world
from jellyfin import wait_for
from world import PREFIX, is_inside, read, tree

FILES = 'Photo,Video,Movie,Episode,Audio,MusicVideo,Book,AudioBook'
SMALL = 100 << 20  # Bytes that a test downloads at most
TRIES = 40


class Existing(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = w = world.W
        libraries = [v for v in w.admin.ask('GET', '/Library/VirtualFolders') if not v['Name'].startswith(PREFIX) and v['Locations']]
        cls.away = [v['Name'] for v in libraries if not all(os.path.isdir(p) for p in v['Locations'])]
        cls.libraries = [v for v in libraries if v['Name'] not in cls.away]
        if cls.away:
            print('     (not looked at, because their drive is not connected: ' + ', '.join(cls.away) + ')')
        if not cls.libraries:
            raise unittest.SkipTest('The server has no libraries yet, or their drives are not connected')
        cls.visitor = w.user('visitor', [])
        w.set_policy('visitor', EnableAllFolders=True)

    def samples(self, user, library, count=3, **query):
        return user.items(parentId=library['ItemId'], recursive='true', includeItemTypes=FILES, limit=count, isMissing='false', **query)

    def small_folder(self, kinds=None):
        """An existing folder of photos and videos that is small enough to download, with its file count and size."""
        for library in self.libraries:
            if library.get('CollectionType') not in ('homevideos', 'photos'):
                continue
            for folder in self.visitor.items(parentId=library['ItemId'], recursive='true', includeItemTypes=kinds or 'PhotoAlbum,Folder', limit=TRIES):
                info = self.visitor.ask('POST', '/Items/Download/Zip/Info', form={'ids': folder['Id']})
                if 1 < info['FileCount'] <= 200 and info['TotalSize'] <= SMALL:
                    return folder, info
        self.skipTest('No photo library has a folder with 2 to 200 files and at most 100 MB')

    def test_1_open(self):
        """Every library opens, and files in it open, download and have a thumbnail if they are pictures"""
        for library in self.libraries:
            with self.subTest(library=library['Name']):
                self.assertEqual(self.visitor.get(f"/Users/{self.visitor.id}/Items/{library['ItemId']}").status, 200)
                for item in self.samples(self.visitor, library):
                    if not os.path.exists(item.get('Path') or ''):
                        continue  # Deleted since the last scan, or not a single file on this computer
                    self.assertEqual(self.visitor.get(f"/Users/{self.visitor.id}/Items/{item['Id']}").status, 200, item['Name'])
                    if os.path.isfile(item['Path']):
                        answer = self.visitor.request('GET', f"/Items/{item['Id']}/Download", headers={'Range': 'bytes=0-999'})
                        with open(item['Path'], 'rb') as f:
                            self.assertEqual((answer.status, answer.body), (206, f.read(1000)), item['Name'])
                    if item['Type'] == 'Photo':
                        image = self.visitor.get(f"/Items/{item['Id']}/Images/Primary", maxWidth=200)
                        self.assertEqual((image.status, image.headers.get('Content-Type', '')[:6]), (200, 'image/'), item['Name'])

    def test_2_download_all(self):
        """Download All knows the number of files and the size of every library"""
        for library in self.libraries:
            with self.subTest(library=library['Name']):
                has_files = any(os.path.isfile(i.get('Path') or '') for i in self.samples(self.visitor, library))
                info = self.visitor.ask('POST', '/Items/Download/Zip/Info', form={'ids': library['ItemId']})
                if has_files:
                    self.assertGreater(info['FileCount'], 0)
                    self.assertGreater(info['TotalSize'], 0)

    def test_3_zip(self):
        """The ZIP of an existing folder has as many files and bytes as announced"""
        folder, info = self.small_folder()
        answer = self.visitor.get('/Items/Download/Zip', ids=folder['Id'])
        self.assertEqual(answer.status, 200)
        archive = zipfile.ZipFile(io.BytesIO(answer.body))
        self.assertIsNone(archive.testzip())
        files = [i for i in archive.infolist() if not i.filename.startswith('_not included')]
        self.assertEqual((len(files), sum(i.file_size for i in files)), (info['FileCount'], info['TotalSize']))

    def test_4_nested(self):
        """Existing libraries that are inside another one work for a user who can only open the inner one"""
        inside = lambda inner, outer: all(any(is_inside(p, q) for q in outer['Locations']) for p in inner['Locations'])
        pairs = [(i, next(o for o in self.libraries if inside(i, o))) for i in self.libraries if any(inside(i, o) for o in self.libraries)]
        if not pairs:
            self.skipTest('No library is inside another one here. The test libraries cover this')
        user = self.w.user('inner-visitor', [])
        for inner, outer in pairs:
            with self.subTest(library=inner['Name']):
                self.w.set_policy('inner-visitor', EnabledFolders=[inner['ItemId']])
                in_reach = [p for v in self.libraries if v is inner for p in v['Locations']]
                self.assertEqual(bool(user.items(parentId=inner['ItemId'])), bool(self.visitor.items(parentId=inner['ItemId'])), 'It looks empty')
                for item in self.samples(self.visitor, inner):
                    self.assertEqual(user.get(f"/Users/{user.id}/Items/{item['Id']}").status, 200, item['Name'])
                others = [i for i in self.samples(self.visitor, outer, 500, sortBy='Random') if i.get('Path') and not any(is_inside(i['Path'], p) for p in in_reach)][:5]
                for item in others:
                    self.assertEqual(user.get(f"/Users/{user.id}/Items/{item['Id']}").status, 404, 'A file from outside opens')

    def test_5_upload(self):
        """A new test user uploads one photo into an existing folder, it is listed, and deleting it leaves everything as it was"""
        if not self.w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')
        folder, _ = self.small_folder('PhotoAlbum')
        user = self.w.user('visitor-uploader', [], EnableContentUploading=True)
        self.w.set_policy('visitor-uploader', EnableAllFolders=True)
        before, listed = tree(folder['Path']), {i['Id'] for i in user.items(parentId=folder['Id'])}
        name, path = f'{PREFIX}{self.w.run}.jpg', self.w.new_file('upload.jpg')
        state = user.ask('POST', '/Uploads', json_body={'FolderId': folder['Id'], 'Name': name, 'Size': os.path.getsize(path), 'LastModified': 0})
        self.assertEqual(user.ask('PATCH', f"/Uploads/{state['Id']}", query={'offset': 0}, data=read(path))['StoredName'], name)
        find = lambda: next((i for i in user.items(parentId=folder['Id']) if os.path.basename(i.get('Path') or '') == name), None)
        try:
            user.ask('POST', f"/Uploads/Folder/{folder['Id']}/Show")
            item = wait_for(find, 30)
            self.assertTrue(item, 'It is not listed')
            self.assertEqual(item.get('UnsyncedUploader'), user.user_name)
            self.assertEqual(user.get(f"/Items/{item['Id']}/Images/Primary", maxWidth=200).status, 200)
            self.assertEqual(tree(folder['Path']), before, 'The library folder on disk changed')
        finally:
            item = wait_for(find, 5)
            if item and is_inside(item['Path'], self.w.upload_folder('visitor-uploader')):
                user.ask('DELETE', f"/Items/{item['Id']}")
        self.assertEqual({i['Id'] for i in user.items(parentId=folder['Id'])}, listed)
