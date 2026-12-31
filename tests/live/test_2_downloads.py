"""Download All and Select: one ZIP file with the folders as on disk."""
import io
import os
import unittest
import zipfile

import world
from jellyfin import Client
from world import read, tree

LIST = '_not included.txt'


class Downloads(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = world.W
        cls.user = cls.w.users['everything']

    def zip(self, *ids, user=None, post=False):
        user, ids = user or self.user, ','.join(ids)
        answer = user.request('POST', '/Items/Download/Zip', form={'ids': ids}) if post else user.get('/Items/Download/Zip', ids=ids)
        self.assertEqual(answer.status, 200, answer)
        self.assertIn('attachment', answer.headers.get('Content-Disposition', ''))
        archive = zipfile.ZipFile(io.BytesIO(answer.body))
        self.assertIsNone(archive.testzip())
        self.assertEqual(len(set(archive.namelist())), len(archive.namelist()), 'A name is twice in the ZIP file')
        return {n: archive.read(n) for n in archive.namelist()}

    def info(self, *ids, user=None):
        return (user or self.user).ask('POST', '/Items/Download/Zip/Info', form={'ids': ','.join(ids)})

    def on_disk(self, folder, name=None):
        """The photos and videos of a folder, by the name that they have in the ZIP file."""
        return {f'{name or os.path.basename(folder)}/{f}': read(os.path.join(folder, f)) for f in tree(folder) if not f.endswith('.txt')}

    def test_single_file(self):
        """A single download is the original file"""
        answer = self.user.get(f"/Items/{self.w.id('Trip/IMG_1.jpg')}/Download")
        self.assertEqual(answer.status, 200)
        self.assertEqual(answer.body, read(os.path.join(self.w.master, 'Trip', 'IMG_1.jpg')))

    def test_folder(self):
        """A folder's ZIP has every photo and video, with its subfolders, and lists what is left out"""
        files = self.zip(self.w.id('Trip'))
        left_out = files.pop(LIST).decode()
        self.assertEqual(files, self.on_disk(os.path.join(self.w.master, 'Trip')))
        self.assertIn('not photos or videos', left_out)

    def test_names(self):
        """The ZIP of a selection is named after the date and time, and the ZIP of a folder after the folder"""
        name = lambda *paths: self.user.get('/Items/Download/Zip', ids=','.join(map(self.w.id, paths))).headers['Content-Disposition']
        self.assertRegex(name('Trip/IMG_1.jpg', 'Trip/IMG_10.jpg'), r'filename="?Jellyfin download \d{4}-\d\d-\d\d \d\d\.\d\d\.\d\d\.zip')
        self.assertRegex(name('Trip/Sub'), r'filename="?Sub\.zip')

    def test_libraries(self):
        """Download All works in photo, movie and show libraries"""
        for label, folder in (('films', self.w.films), ('shows', self.w.shows)):
            files = self.zip(self.w.libraries[label])
            self.assertEqual({n.split('/', 1)[1]: c for n, c in files.items()}, {n.split('/', 1)[1]: c for n, c in self.on_disk(folder).items()}, label)
        files = self.zip(self.w.libraries['small'])
        files.pop(LIST)
        self.assertEqual({n.split('/', 1)[1]: c for n, c in files.items()}, {n.split('/', 1)[1]: c for n, c in self.on_disk(os.path.join(self.w.master, 'Trip')).items()})

    def test_info(self):
        """The file count and size shown before a download are right"""
        disk = self.on_disk(os.path.join(self.w.master, 'Trip'))
        self.assertEqual(self.info(self.w.id('Trip')), {'FileCount': len(disk), 'TotalSize': sum(map(len, disk.values())), 'SkippedCount': 1})

    def test_selection(self):
        """Selected files from different folders come as one ZIP"""
        paths = ['Trip/IMG_1.jpg', 'Trip/clip.mp4', 'Trip2/sibling.jpg', 'Trip/Sub/IMG_1.jpg']
        files = self.zip(*(self.w.id(p) for p in paths))
        self.assertEqual(sorted(files.values()), sorted(read(os.path.join(self.w.master, p)) for p in paths))

    def test_long_selection(self):
        """A selection of 60 files, too long for an address, works"""
        listing = self.w.listing()
        paths = [f'Many/IMG_{n:03}.jpg' for n in range(1, 61)]
        files = self.zip(*(listing[p]['Id'] for p in paths), post=True)
        self.assertEqual(sorted(files.values()), sorted(read(os.path.join(self.w.master, p)) for p in paths))

    def test_missing_files(self):
        """Files that are gone from disk are left out, and an empty download is announced"""
        folder, empty = self.w.id('Missing'), self.w.id('All missing')
        gone, moved = os.path.join(self.w.master, 'Missing', 'gone.jpg'), os.path.join(self.w.master, 'All missing')
        os.remove(gone)
        self.assertEqual(self.info(folder)['FileCount'], 1)
        self.assertEqual([n for n in self.zip(folder) if n != LIST], ['Missing/here.jpg'])
        os.rename(moved, moved + ' away')  # Like a drive that is not connected
        try:
            info = self.info(empty)
            self.assertEqual((info['FileCount'], info['SkippedCount']), (0, 1))
        finally:
            os.rename(moved + ' away', moved)

    def test_hidden_video(self):
        """A video that is hidden from a user stays out of the ZIP, and so does its picture"""
        item = self.w.admin.ask('GET', f"/Users/{self.user.id}/Items/{self.w.id('Other/hidden.mp4')}")
        self.w.admin.ask('POST', f"/Items/{item['Id']}", json_body={**item, 'Tags': [world.PREFIX + 'private']})
        child = self.w.user('child', ['big'], BlockedTags=[world.PREFIX + 'private'])
        self.assertEqual(list(self.zip(self.w.id('Other'), user=child)), ['Other/secret.jpg'])
        self.assertEqual(len(self.zip(self.w.id('Other'))), 3)

    def test_refused(self):
        """No ZIP without signing in, without the download permission, or for a library the user can't open"""
        folder = self.w.id('Trip')
        self.assertEqual(Client(self.w.url).get('/Items/Download/Zip', ids=folder).status, 401)
        self.assertEqual(self.w.user('no-downloads', ['big'], EnableContentDownloading=False).get('/Items/Download/Zip', ids=folder).status, 403)
        other = self.w.user('only-films', ['films'])
        for item in (folder, self.w.libraries['big'], self.w.libraries['small']):
            self.assertEqual(other.get('/Items/Download/Zip', ids=item).status, 404)
            self.assertEqual(other.request('POST', '/Items/Download/Zip/Info', form={'ids': item}).status, 404)


class Deleting(unittest.TestCase):
    def test_delete_video(self):
        """Deleting a home video deletes only that video, not its folder"""
        w, folder = world.W, os.path.join(world.W.master, 'Delete')
        deleter = w.user('deleter', ['big'], EnableContentDeletion=True)
        self.assertEqual(deleter.request('DELETE', f"/Items/{w.id('Delete/video.mp4')}").status, 204)
        left = tree(folder)
        self.assertNotIn('video.mp4', left)
        self.assertTrue({'keep.jpg', 'keep.txt'} <= set(left), left)

    def test_delete_refused(self):
        """Nobody can delete without the permission"""
        w = world.W
        self.assertGreaterEqual(w.users['everything'].request('DELETE', f"/Items/{w.id('Trip/IMG_10.jpg')}").status, 400)
        self.assertTrue(os.path.exists(os.path.join(w.master, 'Trip', 'IMG_10.jpg')))
