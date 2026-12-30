"""Uploads that wait to be moved into the library are easy to find: their order, the filter, the numbers on folders and the list."""
import os
import shutil
import unittest

import world
from jellyfin import wait_for
from world import read

WAITING = ['a first.jpg', 'z second.jpg', 'm third.mp4']  # In the order of uploading


class Unsynced(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = w = world.W
        if not w.uploads:
            raise unittest.SkipTest('Uploads are turned off on this server (UploadsPath)')
        cls.uploader = w.user('tracker', ['big'], EnableContentUploading=True)
        cls.folder = w.id('Track')
        cls.deep = 'New/Day 1/deep.jpg'
        for number, name in enumerate([*WAITING, cls.deep]):
            cls.upload(name, number)
        cls.uploader.ask('POST', f'/Uploads/Folder/{cls.folder}/Show')
        if not wait_for(lambda: w.find('Track/' + cls.deep) and all(w.find('Track/' + n) for n in WAITING), 30):
            raise AssertionError('The uploads are not listed')

    @classmethod
    def upload(cls, name, number):
        path = cls.w.new_file(name, 'video' if name.endswith('4') else 'photo')
        # Windows knows when a file was uploaded, so the date of the photo must not matter. Linux only knows the date of the file.
        changed = 1700000000000 + number * 1000 * (-1 if os.name == 'nt' else 1)
        state = cls.uploader.ask('POST', '/Uploads', json_body={'FolderId': cls.folder, 'Name': name, 'Size': os.path.getsize(path), 'LastModified': changed})
        cls.uploader.ask('PATCH', f"/Uploads/{state['Id']}", query={'offset': 0}, data=read(path))

    def names(self, user=None, **query):
        items = (user or self.uploader).items(**{'parentId': self.folder, 'sortBy': 'Unsynced,IsFolder,SortName', **query})
        return [os.path.basename(i['Path'].replace('\\', '/')) for i in items]

    def waiting(self, user):
        answer = user.get('/Uploads/Waiting')
        self.assertEqual(answer.status, 200, answer)
        return {f['Name']: f for f in answer.json['Folders'] if any(x['Uploader'] == self.uploader.user_name for x in f['Files'])}, answer

    def test_1_order(self):
        """Uploads come first, the newest one on top, whichever order is chosen"""
        newest = WAITING[::-1]
        for order in ('Ascending', 'Descending'):
            names = self.names(sortOrder=order)
            self.assertEqual(names[:3], newest)
            self.assertEqual([n for n in names[3:] if n.startswith('old')], ['old 1.jpg', 'old 2.jpg'][::1 if order == 'Ascending' else -1])
        self.assertEqual(self.names(sortBy='Unsynced,Random')[:3], newest)
        self.assertEqual(self.names(startIndex=2, limit=2)[0], newest[2])
        self.assertNotEqual(self.names(sortBy='IsFolder,SortName')[:3], newest, 'Other apps should keep their order')

    def test_2_filter(self):
        """The filter shows only uploads, from this folder and the folders below it"""
        names = self.names(recursive='true', filters='IsUnsynced', sortBy='Unsynced')
        self.assertEqual(names, ['deep.jpg', *WAITING[::-1]])
        self.assertEqual(self.names(parentId=self.w.id('Many'), recursive='true', filters='IsUnsynced'), [])

    def test_3_counts(self):
        """Folders and libraries say how many uploads are inside"""
        everything = self.w.users['everything']
        self.assertEqual(self.w.find('Track').get('UnsyncedCount'), 4)
        self.assertEqual(self.w.find('Track/New').get('UnsyncedCount'), 1)
        self.assertIsNone(self.w.find('Many').get('UnsyncedCount'))
        views = {v['Id']: v for v in everything.ask('GET', '/UserViews', query={'userId': everything.id})['Items']}
        self.assertGreaterEqual(views[self.w.libraries['big']].get('UnsyncedCount') or 0, 4)

    def test_4_list(self):
        """Uploaders get a list of their own files, without the folders of this computer"""
        folders, answer = self.waiting(self.uploader)
        self.assertEqual([f['Name'] for f in folders['Track']['Files']], WAITING[::-1])
        self.assertEqual(folders['Day 1']['IsNew'], True)
        self.assertEqual({x['Uploader'] for f in answer.json['Folders'] for x in f['Files']}, {self.uploader.user_name})
        self.assertFalse(any(f.get('Path') or f['Sources'] for f in answer.json['Folders']))
        self.assertEqual(self.w.users['everything'].get('/Uploads/Waiting').status, 403)

    def test_5_administrator(self):
        """Administrators also see where the files are and where they belong"""
        folders, _ = self.waiting(self.w.user('administrator', ['big'], IsAdministrator=True))
        source = os.path.join(self.w.upload_folder('tracker'), os.path.basename(self.w.master), 'Track')
        self.assertEqual(folders['Track']['Path'], os.path.join(self.w.master, 'Track'))
        self.assertIn({'Uploader': self.uploader.user_name, 'Path': source}, folders['Track']['Sources'])
        self.assertTrue(os.path.isfile(os.path.join(source, WAITING[0])))

    def test_6_moved(self):
        """After moving a file by hand it is back in its normal place, and the numbers go down"""
        source = os.path.join(self.w.upload_folder('tracker'), os.path.basename(self.w.master), 'Track')
        shutil.move(os.path.join(source, WAITING[2]), os.path.join(self.w.master, 'Track', WAITING[2]))
        self.w.refresh('big')
        self.assertTrue(wait_for(lambda: self.w.find('Track').get('UnsyncedCount') == 3, 90, 1), 'It is still counted')
        names = self.names()
        self.assertEqual((names[:2], WAITING[2] in names), ([WAITING[1], WAITING[0]], True))
        self.assertEqual(len(self.waiting(self.uploader)[0]['Track']['Files']), 2)
