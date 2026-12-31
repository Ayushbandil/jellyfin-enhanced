"""The throwaway libraries, users and files that the tests use on the live server, and their removal.

Everything on the server that belongs to the tests has a name that starts with PREFIX. Nothing else is ever changed.
"""
import json
import os
import secrets
import shutil
import stat
import time

from jellyfin import Client, sign_in, wait_for

PREFIX = 'zz-live-test-'
MARKER = 'made-by-the-live-tests.txt'
RECORDED = '2019-07-15T10:20:30.000000Z'  # When the videos in the folder Sizes were recorded
MANY = 110  # More than the 100 files that phones save one by one

W = None  # The World of this run, set by run.py


def tree(folder):
    """The files below a folder, with forward slashes."""
    return sorted(os.path.relpath(os.path.join(d, f), folder).replace(os.sep, '/') for d, _, files in os.walk(folder) for f in files)


def read(path):
    with open(path, 'rb') as f:
        return f.read()


def is_inside(path, folder):
    path, folder = (os.path.normcase(os.path.realpath(p)) for p in (path, folder))
    return path != folder and path.startswith(folder.rstrip(os.sep) + os.sep)


def deleted_folder(path):
    """Where Jellyfin puts deleted files of the drive that a path is on."""
    path = os.path.realpath(path)
    while not os.path.ismount(path):
        path = os.path.dirname(path)
    return os.path.join(path, 'Jellyfin Deleted')


def remove_tree(path):
    def retry(function, name, _):
        os.chmod(name, stat.S_IWRITE)
        function(name)
    if os.path.isdir(path):
        shutil.rmtree(path, onerror=retry)


class World:
    def __init__(self, admin, ffmpeg, work, server_dir=None):
        self.admin, self.ffmpeg, self.work, self.server_dir = admin, ffmpeg, work, server_dir
        self.url = admin.url
        self.run = secrets.token_hex(3)
        self.media = os.path.join(work, PREFIX + 'media')
        self.source = os.path.join(work, 'files-to-upload')
        self.master, self.films, self.shows = (os.path.join(self.media, n) for n in (PREFIX + 'master', 'films', 'shows'))
        self.deleted = deleted_folder(work)
        self.libraries, self.users, self.passwords = {}, {}, {}
        self.uploads = self.admin.ask('GET', '/System/Configuration').get('UploadsPath') or None

    # What is there before the tests, to see afterwards that it is still the same

    def snapshot(self):
        mine = lambda name: name.startswith(PREFIX)
        libraries = {v['Name']: [v.get('CollectionType'), sorted(v['Locations'])] for v in self.admin.ask('GET', '/Library/VirtualFolders') if not mine(v['Name'])}
        counts = {v['Name']: self.admin.ask('GET', '/Items', query={'parentId': v['ItemId'], 'recursive': 'true', 'limit': 0})['TotalRecordCount']
                  for v in self.admin.ask('GET', '/Library/VirtualFolders') if not mine(v['Name'])}
        users = {u['Name']: u['Policy'] for u in self.admin.ask('GET', '/Users') if not mine(u['Name'])}
        for policy in users.values():
            policy.pop('InvalidLoginAttemptCount', None)  # Changes when someone mistypes a password
        return {'libraries': libraries, 'counts': counts, 'users': users}

    # Setting up

    def check_folder(self):
        os.makedirs(self.work, exist_ok=True)
        if os.listdir(self.work):
            raise SystemExit(f'{self.work} is not empty. If an earlier run was stopped, run this first: python run.py --clean-up')
        for path in (loc for v in self.admin.ask('GET', '/Library/VirtualFolders') for loc in v['Locations']):
            if os.path.normcase(os.path.realpath(path)) == os.path.normcase(os.path.realpath(self.work)) or is_inside(self.work, path):
                raise SystemExit(f'{self.work} is inside one of your libraries. Choose another folder with --work')

    def build(self):
        with open(os.path.join(self.work, MARKER), 'w', encoding='utf-8') as f:
            f.write('The live tests of Jellyfin made this folder and remove it when they end.\n')
        self._make_media()
        self.add_library('big', self.master, 'homevideos')
        self.add_library('films', self.films, 'movies')
        self.add_library('shows', self.shows, 'tvshows')
        self.user('everything', ['big', 'films', 'shows'])
        for name in self.libraries:
            self.refresh(name)
        expected = [f'Many/IMG_{MANY:03}.jpg', 'Trip/Sub/deep.jpg', 'Other/hidden.mp4', 'Videos only/only.mp4']
        if not wait_for(lambda: all(self.find(p) for p in expected), 120, 1):
            raise AssertionError('Jellyfin did not list the test files within two minutes')
        # The library inside the other one comes second, as it did when the problem with it was found
        self.add_library('small', os.path.join(self.master, 'Trip'), 'homevideos')
        self.refresh('small')
        self.set_policy('everything', EnabledFolders=[v for v in self.libraries.values()])
        everything = self.users['everything']
        if not wait_for(lambda: len(everything.items(recursive='true', parentId=self.libraries['films'], includeItemTypes='Movie')) == 2
                        and everything.items(recursive='true', parentId=self.libraries['shows'], includeItemTypes='Episode')
                        and everything.items(parentId=self.libraries['small']), 120, 1):
            raise AssertionError('Jellyfin did not list the test movies and shows within two minutes')

        if self.uploads:
            # Uploaded now and deleted much later, see test_12_deleted.py
            uploader = self.user('emptied', ['big'], EnableContentUploading=True)
            for name in ('first.jpg', 'New/second.jpg'):
                self.upload(uploader, 'Emptied', name)
            self.uploaded_at = time.monotonic()

    def upload(self, uploader, folder, name):
        """Uploads a new photo into a folder of the big test library, and shows it there."""
        path, item = self.new_file(name), self.id(folder)
        state = uploader.ask('POST', '/Uploads', json_body={'FolderId': item, 'Name': name, 'Size': os.path.getsize(path), 'LastModified': 0})
        uploader.ask('PATCH', f"/Uploads/{state['Id']}", query={'offset': 0}, data=read(path))
        uploader.ask('POST', f'/Uploads/Folder/{item}/Show')

    def _make_media(self):
        photo = self.ffmpeg.photo(os.path.join(self.source, 'photo.jpg'), 'orange')
        video = self.ffmpeg.video(os.path.join(self.source, 'video.mp4'))
        self._parts = 0
        for path in ['Trip/IMG_1.jpg', 'Trip/IMG_10.jpg', 'Trip/clip.mp4', 'Trip/clip.jpg', 'Trip/Sub/deep.jpg', 'Trip/Sub/IMG_1.jpg',
                     'Trip2/sibling.jpg', 'Other/secret.jpg', 'Other/hidden.mp4', 'Other/hidden.jpg',
                     *(f'Posters/VID_{n}.{e}' for n in range(1, 4) for e in ('mp4', 'jpg')), 'Posters/photo.jpg',
                     *(f'Many/IMG_{n:03}.jpg' for n in range(1, MANY + 1)),
                     'Delete/video.mp4', 'Delete/video.jpg', 'Delete/keep.jpg', 'Delete/keep.txt',
                     'Missing/here.jpg', 'Missing/gone.jpg', 'All missing/a.jpg',
                     'Upload/old.jpg', 'Move/old.jpg', 'Track/old 1.jpg', 'Track/old 2.jpg', 'Browser/old.jpg', 'Videos only/only.mp4', 'Watched/video.mp4', 'Becomes/video.mp4', 'Emptied/stays.jpg',
                     'Gallery/gal 1 photo.jpg', 'Gallery/gal 2 short.mp4', 'Gallery/gal 5 last.jpg',
                     *('Files/' + n for n in ('Here/off.jpg', 'Here/app.jpg', 'Here/erased.jpg', 'Here/same.jpg', 'Here/Below/deleted.jpg', 'Here/Below/stays.jpg', 'There/same.jpg', 'There/stays.jpg',
                                              'Rename me/inside.jpg', 'Pages/desktop.jpg', 'Pages/phone.jpg', 'Pages/listed.jpg', 'Pages/lookup.jpg', 'Pages/info.jpg', 'Pages/stays.jpg')),
                     'Counted/one.jpg', 'Counted/Below/two.jpg', 'Counted/Below/Deeper/three.mp4', 'Counted/Below/Deeper/notes.txt']:
            self.put(photo if path.endswith('.jpg') else video if path.endswith('.mp4') else None, os.path.join(self.master, *path.split('/')))
        # Browsers don't get 120 pictures per second, so the server has to convert these
        fast = self.ffmpeg.video(os.path.join(self.source, 'fast.mp4'), size='640x360', rate=120, seconds=16)
        for name in ('gal 3 first.mp4', 'gal 4 second.mp4'):
            self.put(fast, os.path.join(self.master, 'Gallery', name))
        for n in range(1, 6):
            self.put(fast, os.path.join(self.master, 'Smooth', f'smooth {n}.mp4'))
        # One minute each. The second one has big pictures, so that converting it takes a while.
        for name, size in (('smooth 6 long.mp4', '1280x720'), ('smooth 7 big.mp4', '3840x2160')):
            short = self.ffmpeg.video(os.path.join(self.source, 'short ' + name), size=size, rate=120, seconds=2)
            self.put(self.ffmpeg.repeat(short, os.path.join(self.source, name), 30), os.path.join(self.master, 'Smooth', name))
        # Smaller sizes are offered for these. The empty space makes them as large as real recordings.
        for size, name in (('1280x720', 'desktop'), ('720x1280', 'upright')):
            self.ffmpeg.recording(os.path.join(self.source, name + '.mp4'), size, 60, 3, RECORDED)
        for name in ('server', 'upright', 'desktop', 'phone', 'background', 'gone', 'app'):
            self.pad(self.put(os.path.join(self.source, ('upright' if name == 'upright' else 'desktop') + '.mp4'), os.path.join(self.master, 'Sizes', f'size {name}.mp4')), 5)
        self.pad(self.put(os.path.join(self.source, 'smooth 7 big.mp4'), os.path.join(self.master, 'Sizes', 'size big.mp4')), 100)
        self.put(photo, os.path.join(self.master, 'Sizes', 'size photo.jpg'))
        self.put(video, os.path.join(self.master, 'Sizes', 'size tiny.mp4'))
        os.makedirs(os.path.join(self.master, 'Counted', 'Empty'))
        self.put(None, os.path.join(self.master, 'Trip', 'notes.txt'))
        for path in ['Zz Test Film (2020)/Zz Test Film (2020).mp4', 'Zz Loose Film (2019).mp4']:
            self.put(video, os.path.join(self.films, *path.split('/')))
        self.put(video, os.path.join(self.shows, 'Zz Test Show', 'Season 01', 'Zz Test Show S01E01.mp4'))

    def put(self, source, target):
        """Copies a file and makes its content unique, so that mixed up files are noticed."""
        self._parts += 1
        os.makedirs(os.path.dirname(target), exist_ok=True)
        data, tail = read(source) if source else b'Just a text\r\n', f'live test {self.run} {self._parts}'.encode()
        if target.endswith('.mp4'):
            tail = (len(tail) + 8).to_bytes(4, 'big') + b'free' + tail
        with open(target, 'wb') as f:
            f.write(data + tail)
        return target

    @staticmethod
    def pad(path, megabytes):
        """Makes a video larger with empty space, which players skip."""
        with open(path, 'ab') as f:
            f.write((megabytes << 20).to_bytes(4, 'big') + b'free')
            f.truncate(f.tell() + (megabytes << 20) - 8)
        return path

    def new_file(self, name, kind='photo', megabytes=0):
        """Makes a unique file to upload."""
        path = os.path.join(self.source, secrets.token_hex(3), *name.split('/'))
        self.put(os.path.join(self.source, 'video.mp4' if kind == 'video' else 'photo.jpg') if kind != 'text' else None, path)
        if megabytes:
            size = megabytes << 20
            with open(path, 'ab') as f:
                f.write(size.to_bytes(4, 'big') + b'free' + os.urandom(size - 8))
        return path

    @staticmethod
    def name(label):
        return PREFIX + label

    def add_library(self, label, path, kind):
        name = self.name(label)
        options = {'EnablePhotos': True, 'EnableRealtimeMonitor': False, 'EnableInternetProviders': False, 'SaveLocalMetadata': False,
                   # Nothing about the test files is looked up on the internet
                   'TypeOptions': [{'Type': t, 'MetadataFetchers': [], 'ImageFetchers': []} for t in ('Movie', 'Series', 'Season', 'Episode')],
                   'PathInfos': [{'Path': path}]}
        self.admin.ask('POST', '/Library/VirtualFolders', query={'name': name, 'collectionType': kind, 'refreshLibrary': 'false'}, json_body={'LibraryOptions': options})
        self.libraries[label] = next(v['ItemId'] for v in self.admin.ask('GET', '/Library/VirtualFolders') if v['Name'] == name)

    def refresh(self, label):
        """Looks for changes in one test library. Never starts a scan of all libraries."""
        self.admin.ask('POST', f'/Items/{self.libraries[label]}/Refresh', query={'recursive': 'true', 'metadataRefreshMode': 'Default', 'imageRefreshMode': 'Default'})

    def user(self, label, libraries, **policy):
        """Makes a user who can open these test libraries, and signs in."""
        name, password = f'{PREFIX}{self.run}-{label}', secrets.token_urlsafe(18)
        user = self.admin.ask('POST', '/Users/New', json_body={'Name': name, 'Password': password})
        self.passwords[label] = password
        self.users[label] = Client(self.url, None, user['Id'], label)
        self.set_policy(label, EnableAllFolders=False, EnabledFolders=[self.libraries[n] for n in libraries], IsHidden=True, **policy)
        self.users[label] = client = sign_in(self.url, name, password, f'{self.run}-{label}')
        client.user_name = name
        return client

    def policy(self, label):
        return self.admin.ask('GET', f'/Users/{self.users[label].id}')['Policy']

    def set_policy(self, label, **changes):
        self.admin.ask('POST', f'/Users/{self.users[label].id}/Policy', json_body={**self.policy(label), **changes})

    # Looking things up

    def listing(self, folder=None):
        """The items of the big test library or one of its folders by path, such as 'Trip/IMG_1.jpg'."""
        everything = self.users['everything']
        items = self.admin.ask('GET', '/Items', query={'userId': everything.id, 'recursive': 'true', 'fields': 'Path', 'parentId': folder or self.libraries['big']})['Items']
        return {self.short(i['Path']): i for i in items if i.get('Path')}

    def short(self, path):
        for root in (self.master, *([] if not self.uploads else [self.uploads])):
            if is_inside(path, root):
                parts = os.path.relpath(path, root).split(os.sep)
                return '/'.join(parts if root == self.master else parts[2:])
        return path

    def find(self, path):
        return self.listing().get(path)

    def id(self, path):
        item = self.find(path)
        if not item:
            raise AssertionError(f'{path} is not in the test library')
        return item['Id']

    def upload_folder(self, label):
        """Where the uploads of a test user are on disk."""
        return os.path.join(self.uploads, self.users[label].user_name)

    # Cleaning up

    def remove(self):
        """Removes what this run made. Returns what could not be removed."""
        problems = []
        remove_leftovers(self.admin, self.work, self.uploads, problems, lambda name: name.startswith(f'{PREFIX}{self.run}-'), set(self.libraries.values()))
        return problems

    @staticmethod
    def _try(problems, action):
        try:
            action()
        except (AssertionError, OSError) as e:
            problems.append(str(e))


def remove_leftovers(admin, work, uploads, problems, is_mine, library_ids=None):
    """Removes test users, test libraries, test uploads and the test folder. Only things with the prefix of the tests."""
    attempt = lambda action: World._try(problems, action)
    for playlist in admin.ask('GET', '/Items', query={'recursive': 'true', 'includeItemTypes': 'Playlist'})['Items']:
        if playlist['Name'].startswith(PREFIX) and is_mine(playlist['Name']):
            attempt(lambda: admin.ask('DELETE', f"/Items/{playlist['Id']}"))
    for user in admin.ask('GET', '/Users'):
        if user['Name'].startswith(PREFIX) and is_mine(user['Name']):
            attempt(lambda: admin.ask('DELETE', f"/Users/{user['Id']}"))
    if uploads and os.path.isdir(uploads):
        for name in os.listdir(uploads):
            if name.startswith(PREFIX) and is_mine(name):
                attempt(lambda: remove_tree(os.path.join(uploads, name)))
    # Files that the tests deleted. Folders of real libraries and people never have the prefix.
    for folder in {deleted_folder(work), *([os.path.join(deleted_folder(uploads), os.path.basename(uploads))] if uploads else [])}:
        for name in os.listdir(folder) if os.path.isdir(folder) else []:
            if name.startswith(PREFIX) and (is_mine(name) or name == PREFIX + 'master'):
                attempt(lambda: remove_tree(os.path.join(folder, name)))
    if library_ids is None:
        for key in admin.ask('GET', '/Auth/Keys')['Items']:
            if (key.get('AppName') or '').startswith(PREFIX) and key['AccessToken'] != admin.token:
                attempt(lambda: admin.ask('DELETE', '/Auth/Keys/' + key['AccessToken']))
    for library in admin.ask('GET', '/Library/VirtualFolders'):
        if library['Name'].startswith(PREFIX) and (library_ids is None or library['ItemId'] in library_ids):
            attempt(lambda: admin.ask('DELETE', '/Library/VirtualFolders', query={'name': library['Name'], 'refreshLibrary': 'false'}))
    if os.path.isfile(os.path.join(work, MARKER)):
        attempt(lambda: remove_tree(work))
    # Jellyfin keeps the entries of removed libraries until the next scan, and shows them in the search. Folders take everything in them along.
    for kind in ('Folder', 'CollectionFolder', None):
        for item in entries(admin, work, uploads):
            # Deleting an entry deletes its file too, so this only takes entries without one. An entry inside another one may be gone already.
            if kind in (item['Type'], None) and not os.path.exists(item['Path']):
                admin.request('DELETE', f"/Items/{item['Id']}")
    left = entries(admin, work, uploads)
    if left:
        problems.append(f"{len(left)} entries of the tests are still in the database, such as {left[0]['Path']}")


def entries(admin, work, uploads):
    """What the database has about the test files and libraries, also after their files are gone."""
    media, own_uploads = os.path.join(work, PREFIX + 'media'), os.path.join(uploads, PREFIX) if uploads else None
    items = admin.ask('GET', '/Items', query={'recursive': 'true', 'fields': 'Path', 'enableImages': 'false', 'enableUserData': 'false'})['Items']
    return [i for i in items if i.get('Path') and (
        is_inside(i['Path'], media) or own_uploads and os.path.normcase(i['Path']).startswith(os.path.normcase(own_uploads))
        or i['Type'] == 'CollectionFolder' and os.path.basename(i['Path'].replace('\\', '/')).startswith(PREFIX))]
