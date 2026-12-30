"""Uploads: only for allowed users, checked, resumable, and never written into a library folder."""
import hashlib
import os
import shutil
import unittest

import world
from jellyfin import sign_in, wait_for
from world import read, tree

PIECE = 16 << 20
HEIC = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'photo.heic')


class Uploads(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = world.W
        if not cls.w.uploads:
            raise unittest.SkipTest('Uploads are turned off on this server (UploadsPath)')
        cls.uploader = cls.w.user('uploader', ['big'], EnableContentUploading=True)
        cls.folder = cls.w.id('Upload')

    def start(self, path, name=None, folder=None, user=None, size=None):
        return (user or self.uploader).request('POST', '/Uploads', json_body={
            'FolderId': folder or self.folder, 'Name': name or os.path.basename(path), 'Size': size or os.path.getsize(path), 'LastModified': 1700000000000})

    def upload(self, path, name=None, folder=None, user=None, pieces=None):
        """Uploads a file like the web page does. Stops early after some pieces, if asked."""
        user, data = user or self.uploader, read(path)
        answer = self.start(path, name, folder, user)
        while answer.status == 200 and not answer.json.get('StoredName') and pieces != 0:
            state = answer.json
            answer = user.request('PATCH', f"/Uploads/{state['Id']}", query={'offset': state['Offset']}, data=data[state['Offset']:state['Offset'] + PIECE])
            pieces = pieces and pieces - 1
        return answer

    def assertStored(self, answer, name):
        self.assertEqual((answer.status, answer.status == 200 and answer.json.get('StoredName')), (200, name), answer)

    def assertRefused(self, answer, status, code):
        self.assertEqual((answer.status, answer.status >= 400 and answer.json.get('Code')), (status, code), answer)

    def show(self, folder=None, user=None):
        (user or self.uploader).ask('POST', f'/Uploads/Folder/{folder or self.folder}/Show')

    def waiting(self, user='uploader'):
        """The path of a user's waiting uploads for the big test library."""
        return os.path.join(self.w.upload_folder(user), os.path.basename(self.w.master))

    def test_01_permission(self):
        """Users without "Allow uploads" are refused, and so is an API key"""
        path = self.w.new_file('refused.jpg')
        new = self.w.user('not-allowed', ['big'])
        self.assertIs(self.w.policy('not-allowed')['EnableContentUploading'], False, 'It has to be off for new users')
        self.assertRefused(self.start(path, user=new), 403, 'NotAllowed')
        self.assertRefused(self.start(path, user=self.w.admin), 403, 'NotAllowed')
        self.assertIs(new.get(f'/Uploads/Folder/{self.folder}').json['CanUpload'], False)

    def test_02_kinds(self):
        """Photos and videos arrive in the same folders as in the library, and the library folder is not touched"""
        before = tree(os.path.join(self.w.master, 'Upload'))
        for name, kind in (('kind.jpg', 'photo'), ('kind.mp4', 'video'), ('New Folder/Day 1/deep upload.jpg', 'photo'), ('ümläut 日本.jpg', 'photo')):
            path = self.w.new_file(name, kind)
            self.assertStored(self.upload(path, name), name.split('/')[-1])
            self.assertEqual(read(os.path.join(self.waiting(), 'Upload', *name.split('/'))), read(path), name)
        self.assertEqual(tree(os.path.join(self.w.master, 'Upload')), before)

    def test_03_listed(self):
        """Uploads are listed right away, marked as unsynced, with thumbnails"""
        for name, kind in (('listed photo.jpg', 'photo'), ('listed video.mp4', 'video')):
            self.assertStored(self.upload(self.w.new_file(name, kind)), name)
        self.show()
        everything = self.w.users['everything']
        for name in ('listed photo.jpg', 'listed video.mp4'):
            item = wait_for(lambda: self.w.find('Upload/' + name), 30)
            self.assertTrue(item, name + ' is not listed')
            self.assertEqual(item.get('UnsyncedUploader'), self.uploader.user_name)
            image = wait_for(lambda: (a := everything.get(f"/Items/{item['Id']}/Images/Primary")).status == 200 and a, 30)
            self.assertTrue(image and len(image.body) > 200, name + ' has no thumbnail')
        self.assertFalse(self.w.find('Upload/old.jpg').get('UnsyncedUploader'))

    def test_04_names(self):
        """Dangerous names and other file types are refused"""
        path = self.w.new_file('good.jpg')
        for name in ('../out.jpg', '..\\out.jpg', 'CON.jpg', 'a:b.jpg', 'dot./a.jpg', '/a.jpg', '.hidden.jpg', 'x' * 201 + '.jpg'):
            self.assertRefused(self.upload(path, name), 400, 'BadName')
        for name in ('program.exe', 'page.html', 'notes.txt', 'photo.jpg.exe'):
            self.assertRefused(self.upload(path, name), 415, 'Type')

    def test_05_content(self):
        """A text file that is named .jpg or .mp4 is refused, and nothing of it stays"""
        for name in ('fake.jpg', 'fake.mp4', 'fake.heic'):
            self.assertRefused(self.upload(self.w.new_file(name, 'text')), 415, 'Content')
            self.assertFalse(os.path.exists(os.path.join(self.waiting(), 'Upload', name)))

    def test_06_heic(self):
        """iPhone photos (HEIC) get a preview that browsers can show, and the download is the original"""
        self.check_heic(HEIC, 'iphone.heic')

    def test_07_jpg_named_heic(self):
        """JPG photos that are named .HEIC are accepted and get a preview"""
        self.check_heic(self.w.new_file('renamed.jpg'), 'IMG_0001.HEIC')

    def check_heic(self, path, name):
        self.assertStored(self.upload(path, name), name)
        self.show()
        item = wait_for(lambda: self.w.find('Upload/' + name), 30)
        self.assertTrue(item, 'It is not listed')
        everything = self.w.users['everything']
        image = everything.get(f"/Items/{item['Id']}/Images/Primary", maxWidth=300)
        self.assertEqual(image.status, 200, image)
        self.assertIn(image.headers.get('Content-Type'), ('image/jpeg', 'image/webp', 'image/png'))
        self.assertEqual(everything.get(f"/Items/{item['Id']}/Download").body, read(path))

    def test_08_same_file(self):
        """The same file again is skipped, and another photo with the same name is kept too"""
        first, second = self.w.new_file('image.jpg'), self.w.new_file('image.jpg')
        with open(second, 'ab') as f:
            f.write(b'longer')
        self.assertStored(self.upload(first), 'image.jpg')
        self.assertRefused(self.upload(first), 409, 'Duplicate')
        self.assertStored(self.upload(second), 'image (1).jpg')
        self.assertRefused(self.upload(second), 409, 'Duplicate')
        self.assertRefused(self.upload(os.path.join(self.w.master, 'Upload', 'old.jpg')), 409, 'Duplicate')

    def test_09_resume(self):
        """A large file continues where it stopped and arrives unchanged"""
        path = self.w.new_file('large.mp4', 'video', megabytes=33)
        state = self.upload(path, pieces=1).json
        self.assertEqual(state['Offset'], PIECE)
        self.assertRefused(self.uploader.request('PATCH', f"/Uploads/{state['Id']}", query={'offset': 5}, data=b'wrong place'), 409, 'Offset')
        again = self.start(path).json
        self.assertEqual((again['Id'], again['Offset']), (state['Id'], PIECE))
        self.assertStored(self.upload(path), 'large.mp4')
        digest = lambda p: hashlib.sha256(read(p)).hexdigest()
        self.assertEqual(digest(os.path.join(self.waiting(), 'Upload', 'large.mp4')), digest(path))

    def test_10_cancel(self):
        """Cancelling removes the part that arrived, and nobody else can continue or cancel it"""
        used = lambda: self.uploader.get(f'/Uploads/Folder/{self.folder}').json['UsedBytes']
        before, path = used(), self.w.new_file('cancelled.mp4', 'video', megabytes=17)
        upload = self.upload(path, pieces=1).json['Id']
        self.assertGreater(used(), before)
        stranger = self.w.user('stranger', ['big'], EnableContentUploading=True)
        self.assertEqual(stranger.request('DELETE', f'/Uploads/{upload}').status, 404)
        self.assertEqual(stranger.request('PATCH', f'/Uploads/{upload}', query={'offset': PIECE}, data=b'x').status, 404)
        self.assertEqual(self.uploader.request('DELETE', f'/Uploads/{upload}').status, 204)
        self.assertEqual(used(), before)
        self.assertEqual(self.uploader.get(f'/Uploads/{upload}').status, 404)

    def test_11_limits(self):
        """The limits per user and per file are kept"""
        path = self.w.new_file('limit.mp4', 'video')
        limited = self.w.user('limited', ['big'], EnableContentUploading=True, UploadLimitGigabytes=1)
        self.assertEqual(self.w.policy('limited')['UploadLimitGigabytes'], 1)
        self.assertRefused(self.start(path, user=limited, size=2 << 30), 413, 'OverLimit')
        self.assertRefused(self.start(path, size=10 ** 13), 413, 'TooLarge')

    def test_12_where(self):
        """Uploads only go into photo and home video libraries that the user can open"""
        path = self.w.new_file('where.jpg')
        films = self.w.user('films-uploader', ['films'], EnableContentUploading=True)
        for folder in (self.w.libraries['films'], self.folder, self.w.libraries['big']):
            self.assertRefused(self.start(path, folder=folder, user=films), 404, 'NoFolder')

    def test_13_nested_library(self):
        """Uploads into a library inside another one are seen by both libraries' users"""
        inner = self.w.user('inner-uploader', ['small'], EnableContentUploading=True)
        outsider = self.w.user('outsider', ['films'])
        folder = self.w.id('Trip/Sub')
        self.assertStored(self.upload(self.w.new_file('nested upload.jpg'), folder=folder, user=inner), 'nested upload.jpg')
        self.show(folder, inner)
        item = wait_for(lambda: self.w.find('Trip/Sub/nested upload.jpg'), 30)
        self.assertTrue(item, 'It is not listed')
        for user, status in ((inner, 200), (self.uploader, 200), (outsider, 404)):
            self.assertEqual(user.get(f"/Users/{user.id}/Items/{item['Id']}").status, status, user.name)
        self.assertEqual(inner.names(recursive='true', searchTerm='nested upload'), ['nested upload'])
        self.assertEqual(inner.request('DELETE', f"/Items/{item['Id']}").status, 204)  # Other tests count the files in this folder

    def test_14_deleting(self):
        """Uploaders can delete their own waiting uploads, but no library files"""
        self.assertStored(self.upload(self.w.new_file('mine.jpg')), 'mine.jpg')
        self.show()
        item = wait_for(lambda: self.w.find('Upload/mine.jpg'), 30)
        folder, before = os.path.join(self.waiting(), 'Upload'), tree(os.path.join(self.waiting(), 'Upload'))
        self.assertEqual(self.uploader.request('DELETE', f"/Items/{item['Id']}").status, 204)
        self.assertEqual(sorted(set(before) - set(tree(folder))), ['mine.jpg'])
        self.assertGreaterEqual(self.uploader.request('DELETE', f"/Items/{self.w.id('Upload/old.jpg')}").status, 400)
        self.assertTrue(os.path.exists(os.path.join(self.w.master, 'Upload', 'old.jpg')))

    def test_15_moving(self):
        """After moving uploads into the library by hand, the mark is gone and favorites stay"""
        folder, everything = self.w.id('Move'), self.w.users['everything']
        names = ['moved photo.jpg', 'moved video.mp4', 'Day 1/moved deep.jpg']
        for name in names:
            self.assertStored(self.upload(self.w.new_file(name, 'video' if name.endswith('4') else 'photo'), name, folder), name.split('/')[-1])
        self.show(folder)
        before = wait_for(lambda: (x := self.w.listing()) and all('Move/' + n in x for n in names) and x, 30)
        self.assertTrue(before, 'They are not listed')
        for name in names:
            everything.ask('POST', f"/UserFavoriteItems/{before['Move/' + name]['Id']}", query={'userId': everything.id})
        source = os.path.join(self.waiting(), 'Move')
        for name in os.listdir(source):
            shutil.move(os.path.join(source, name), os.path.join(self.w.master, 'Move', name))
        self.w.refresh('big')

        def is_synced():
            now = self.w.listing()
            return all('Move/' + n in now and not now['Move/' + n].get('UnsyncedUploader') for n in names) and now
        after = wait_for(is_synced, 90, 1)
        self.assertTrue(after, 'They are still marked, or gone')
        for name in names:
            self.assertEqual(after['Move/' + name]['Id'], before['Move/' + name]['Id'])
            self.assertTrue(everything.ask('GET', f"/Users/{everything.id}/Items/{after['Move/' + name]['Id']}")['UserData']['IsFavorite'], name)

    def test_16_video_only_folder(self):
        """A folder with only videos accepts its first photo, and uploads continue after it"""
        folder = self.w.id('Videos only')
        for name in ('first photo.jpg', 'second photo.jpg'):
            self.assertStored(self.upload(self.w.new_file(name), folder=folder), name)
            self.show(folder)
            self.assertTrue(wait_for(lambda: self.w.find('Videos only/' + name), 30), name + ' is not listed')

    def test_17_lockout(self):
        """Five wrong passwords lock an account, and one wrong password after unlocking does not lock it again"""
        locked = self.w.user('locked', ['films'], LoginAttemptsBeforeLockout=5)
        attempt = lambda password: sign_in(self.w.url, locked.user_name, password, 'lockout')
        for _ in range(5):
            self.assertEqual(attempt('wrong').status, 401)
        self.assertTrue(self.w.policy('locked')['IsDisabled'])
        self.w.set_policy('locked', IsDisabled=False)
        attempt('wrong')
        self.assertFalse(self.w.policy('locked')['IsDisabled'], 'It was locked again by one wrong password')
        self.assertTrue(attempt(self.w.passwords['locked']).token)
