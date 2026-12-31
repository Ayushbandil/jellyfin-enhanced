"""Organizing files: who may do it, deleting into Jellyfin Deleted, putting back, renaming, moving, history, and the pages for it."""
import os
import time
import unittest

import world
from browser import BrowserTest, Page
from jellyfin import wait_for


def do(user, path, body=None):
    """Does something with files and waits until it is done. Returns the result, or the refused answer."""
    answer = user.request('POST', '/Files/' + path, json_body=body)
    if answer.status != 200:
        return answer
    job = answer.json
    while job['State'] != 'Finished':
        time.sleep(0.3)
        job = user.ask('GET', '/Files/Jobs/' + job['Id'])
    return job['Result']


class Files(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        w = cls.w = world.W
        cls.me = w.user('organizer', ['big'], EnableFileOrganizing=True, EnableFileDeletion=True, EnableFileErasing=True)

    def path(self, name):
        return os.path.join(self.w.master, *name.split('/'))

    def trash(self, name):
        return os.path.join(self.w.deleted, os.path.basename(self.w.master), *name.split('/'))

    def favorite(self, name):
        self.me.ask('POST', '/UserFavoriteItems/' + self.w.id(name))

    def assertFavorite(self, name):
        self.assertTrue(self.me.ask('GET', '/Items/' + self.w.id(name), query={'userId': self.me.id})['UserData']['IsFavorite'], name + ' is no favorite any more')

    def assertDone(self, result, count=1):
        self.assertIsInstance(result, dict, result)
        self.assertEqual((result['Done'], result['Total']), (count, count), result)

    def assertRefused(self, answer, status=403):
        self.assertNotIsInstance(answer, dict, answer)
        self.assertEqual(answer.status, status, answer)

    def test_1_off(self):
        """New users can't delete, rename or move, Jellyfin's own delete setting is not enough, and apps with a key can't delete"""
        w, item = self.w, self.w.id('Files/Here/off.jpg')
        w.user('plain', ['big'])
        self.assertFalse(any(w.policy('plain')[p] for p in ('EnableFileOrganizing', 'EnableFileDeletion', 'EnableFileErasing')))
        for user in (w.users['plain'], w.user('old-setting', ['big'], EnableContentDeletion=True)):
            self.assertRefused(do(user, 'Delete', {'ItemIds': [item]}))
            self.assertRefused(do(user, 'Rename', {'ItemId': item, 'Name': 'new.jpg'}))
            self.assertRefused(do(user, 'Move', {'ItemIds': [item], 'DestinationId': w.id('Files/There')}))
            self.assertRefused(user.request('GET', '/Files/Deleted'))
            self.assertGreaterEqual(user.request('DELETE', '/Items/' + item).status, 400)
        self.assertGreaterEqual(w.admin.request('DELETE', '/Items/' + item).status, 400)
        self.assertTrue(os.path.exists(self.path('Files/Here/off.jpg')))

    def test_2_delete(self):
        """Deleting moves a file to Jellyfin Deleted with the same folders, and putting it back keeps the favorite"""
        name = 'Files/Here/Below/deleted.jpg'
        content = world.read(self.path(name))
        self.favorite(name)
        self.assertDone(do(self.me, 'Delete', {'ItemIds': [self.w.id(name)]}))
        self.assertFalse(os.path.exists(self.path(name)))
        self.assertEqual(world.read(self.trash(name)), content)
        self.assertIsNone(self.w.find(name))
        entry = next(f for f in self.me.ask('GET', '/Files/Deleted')['Files'] if f['Name'] == 'deleted.jpg')
        self.assertDone(do(self.me, 'Deleted/PutBack', {'Ids': [entry['Id']]}))
        self.assertEqual(world.read(self.path(name)), content)
        self.assertFalse(os.path.exists(self.trash(name)))
        self.assertFavorite(name)

    def test_3_other_apps(self):
        """Deleting in the Jellyfin apps for phones and TVs moves files to Jellyfin Deleted too"""
        name = 'Files/Here/app.jpg'
        self.assertEqual(self.me.request('DELETE', '/Items/' + self.w.id(name)).status, 204)
        self.assertFalse(os.path.exists(self.path(name)))
        self.assertTrue(os.path.exists(self.trash(name)))

    def test_4_many(self):
        """More than 100 files are only deleted after typing what is asked for"""
        folder = self.w.id('Many')
        check = self.me.ask('POST', '/Files/Check', json_body={'ItemIds': [folder]})
        self.assertEqual((check['Files'], check['Confirm']), (world.MANY, 'Many'))
        self.assertRefused(do(self.me, 'Delete', {'ItemIds': [folder]}), 409)
        self.assertEqual(self.me.request('DELETE', '/Items/' + folder).status, 409)
        self.assertEqual(len(os.listdir(self.path('Many'))), world.MANY)

    def test_5_rename(self):
        """A renamed folder keeps the favorites in it, and can be undone"""
        self.favorite('Files/Rename me/inside.jpg')
        result = do(self.me, 'Rename', {'ItemId': self.w.id('Files/Rename me'), 'Name': 'Renamed'})
        self.assertDone(result)
        self.assertTrue(os.path.exists(self.path('Files/Renamed/inside.jpg')))
        self.assertFavorite('Files/Renamed/inside.jpg')
        self.assertDone(do(self.me, f"History/{result['Id']}/Undo"))
        self.assertTrue(os.path.exists(self.path('Files/Rename me/inside.jpg')))
        self.assertFavorite('Files/Rename me/inside.jpg')

    def test_6_move(self):
        """A new folder, moving into it, and a name that is taken there gets a number instead of replacing a file"""
        self.assertDone(do(self.me, 'Folder', {'ParentId': self.w.id('Files'), 'Name': 'New one'}))
        there = world.read(self.path('Files/There/same.jpg'))
        self.assertDone(do(self.me, 'Move', {'ItemIds': [self.w.id('Files/There/same.jpg')], 'DestinationId': self.w.id('Files/New one')}))
        here = world.read(self.path('Files/Here/same.jpg'))
        self.assertDone(do(self.me, 'Move', {'ItemIds': [self.w.id('Files/Here/same.jpg')], 'DestinationId': self.w.id('Files/New one')}))
        self.assertEqual(world.read(self.path('Files/New one/same.jpg')), there)
        self.assertEqual(world.read(self.path('Files/New one/same (2).jpg')), here)
        self.assertTrue(self.w.find('Files/New one/same (2).jpg'))

    def test_7_bad_names(self):
        """Names can't lead out of the folder, and the main folder of a library stays"""
        item = self.w.id('Files/Here/off.jpg')
        for name in ('../out.jpg', 'a/b.jpg', 'a\\b.jpg', '..', 'CON.jpg', 'a?.jpg', ''):
            self.assertGreaterEqual(getattr(do(self.me, 'Rename', {'ItemId': item, 'Name': name}), 'status', 200), 400, name)
        self.assertGreaterEqual(getattr(do(self.me, 'Delete', {'ItemIds': [self.w.libraries['big']]}), 'status', 200), 400)
        self.assertTrue(os.path.exists(self.path('Files/Here/off.jpg')))

    def test_8_chosen_library(self):
        """Who may only organize one library can't touch files outside of it"""
        w = self.w
        inner = w.user('inner-organizer', ['big'], EnableFileOrganizing=True, EnableFileDeletion=True, FileManagementFolders=[w.libraries['small']])
        self.assertRefused(do(inner, 'Delete', {'ItemIds': [w.id('Files/Here/off.jpg')]}))
        self.assertRefused(do(inner, 'Move', {'ItemIds': [w.id('Trip/IMG_1.jpg')], 'DestinationId': w.id('Files/There')}))
        self.assertTrue(os.path.exists(self.path('Trip/IMG_1.jpg')))

    def test_9_erase(self):
        """Erasing for good needs its own permission and the password"""
        w, name = self.w, 'Files/Here/erased.jpg'
        self.assertDone(do(self.me, 'Delete', {'ItemIds': [w.id(name)]}))
        entry = next(f for f in self.me.ask('GET', '/Files/Deleted')['Files'] if f['Name'] == 'erased.jpg')['Id']
        self.assertRefused(do(w.user('no-erasing', ['big'], EnableFileDeletion=True), 'Deleted/Erase', {'Ids': [entry], 'Password': w.passwords['no-erasing']}))
        self.assertRefused(do(self.me, 'Deleted/Erase', {'Ids': [entry], 'Password': 'wrong'}))
        self.assertTrue(os.path.exists(self.trash(name)))
        self.assertDone(do(self.me, 'Deleted/Erase', {'Ids': [entry], 'Password': w.passwords['organizer']}))
        self.assertFalse(os.path.exists(self.trash(name)))

    def test_10_uploads(self):
        """A waiting upload moves into the library with a button, and its original stays in Jellyfin Deleted if it was copied"""
        w = self.w
        if not w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')
        uploader = w.user('files-uploader', ['big'], EnableContentUploading=True)
        w.upload(uploader, 'Files/There', 'uploaded.jpg')
        find = lambda user: [f for x in user.ask('GET', '/Uploads/Waiting')['Folders'] if x['CanMove'] for f in x['Files'] if f['Name'] == 'uploaded.jpg']
        files = wait_for(lambda: find(self.me), 30)
        self.assertTrue(files, 'It is not in the list')
        self.assertEqual(find(uploader), [])
        self.assertRefused(do(uploader, 'MoveUploads', {'Keys': [files[0]['Key']]}))
        self.assertDone(do(self.me, 'MoveUploads', {'Keys': [files[0]['Key']]}))
        self.assertTrue(os.path.exists(self.path('Files/There/uploaded.jpg')))
        self.assertEqual(find(self.me), [])


class FilePages(BrowserTest):
    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        world.W.user('page-organizer', ['big'], EnableFileOrganizing=True, EnableFileDeletion=True)

    def open_menu(self, page, name):
        page.open(world.W.id('Files/Pages'))
        card = page.visible('.card').filter(has_text=name).first
        card.wait_for()
        if not page.phone:
            card.hover()
        page.press(card.locator('[data-action="menu"]'))
        page.page.wait_for_timeout(500)

    def check_delete(self, phone):
        page, name = Page(self, 'page-organizer', phone), 'phone' if phone else 'desktop'
        file = os.path.join(world.W.master, 'Files', 'Pages', name + '.jpg')
        self.open_menu(page, name)
        page.press('.actionSheet [data-id="delete"]')
        self.assertIn('Jellyfin Deleted', page.question())
        page.press('.filesDialog .btnSubmit')
        page.page.wait_for_selector('.filesNoticeButton')
        self.assertFalse(os.path.exists(file))
        page.press('.filesNoticeButton')
        self.assertTrue(wait_for(lambda: os.path.exists(file), 20), 'Undo did not bring it back')

    def test_1_desktop(self):
        """Deleting in the menu of a photo, and Undo, on a computer"""
        self.check_delete(False)

    def test_2_phone(self):
        """Deleting in the menu of a photo, and Undo, on a phone"""
        self.check_delete(True)

    def test_3_page(self):
        """The page with deleted files puts one back, and only users with the permission see its link"""
        w = world.W
        do(w.users['page-organizer'], 'Delete', {'ItemIds': [w.id('Files/Pages/listed.jpg')]})
        page = Page(self, 'page-organizer')
        page.press('a[href="#/files"]')
        row = page.page.locator('.fileRow').filter(has_text='listed.jpg')
        page.press(row.locator('.btnPutBack'))
        self.assertTrue(wait_for(lambda: os.path.exists(os.path.join(w.master, 'Files', 'Pages', 'listed.jpg')), 20))
        self.assertEqual(Page(self, 'everything').page.locator('a[href="#/files"]').count(), 0)

    def test_4_search(self):
        """Search results follow a delete and its Undo"""
        for phone in (False, True):
            page = Page(self, 'page-organizer', phone)
            page.page.goto(world.W.url + '/web/#/search?query=lookup')
            card = page.visible('.searchResults .card').filter(has_text='lookup')
            card.first.wait_for()
            if not phone:
                card.first.hover()
            page.press(card.locator('[data-action="menu"]'))
            page.page.wait_for_timeout(500)
            page.press('.actionSheet [data-id="delete"]')
            page.question()
            page.press('.filesDialog .btnSubmit')
            page.page.wait_for_selector('.filesNoticeButton')
            self.assertTrue(wait_for(lambda: card.count() == 0, 10), 'The deleted photo is still in the results')
            page.press('.filesNoticeButton')
            self.assertTrue(wait_for(lambda: card.count() == 1, 20), 'Undo did not bring it back')

    def test_5_info(self):
        """The info page goes on with a renamed photo, and with the old name after Undo"""
        for phone in (False, True):
            page = Page(self, 'page-organizer', phone)
            server = page.page.evaluate('() => ApiClient.serverId()')
            page.page.goto(f"{world.W.url}/web/#/details?id={world.W.id('Files/Pages/info.jpg')}&serverId={server}")
            title = lambda: ' '.join(page.visible('.itemName').all_inner_texts())
            self.assertTrue(wait_for(lambda: 'info' in title(), 20))
            page.press('.btnMoreCommands')
            page.page.wait_for_timeout(500)
            page.press('.actionSheet [data-id="renamefile"]')
            page.question()
            page.page.fill('.filesDialog .txtName', 'changed')
            page.press('.filesDialog .btnSubmit')
            page.page.wait_for_selector('.filesNoticeButton')
            self.assertTrue(wait_for(lambda: 'changed' in title(), 15), 'The page still shows the old name')
            page.press('.filesNoticeButton')
            self.assertTrue(wait_for(lambda: 'info' in title(), 20), 'The page does not show the old name after Undo')

    def test_6_main_folder(self):
        """The menu of a folder that is another library too doesn't offer what can't work there"""
        page = Page(self, 'page-organizer')
        page.open(world.W.libraries['big'])
        card = page.visible('.card').filter(has_text='Trip').first
        card.wait_for()
        card.hover()
        page.press(card.locator('[data-action="menu"]'))
        page.page.wait_for_timeout(700)
        self.assertEqual(page.visible('.actionSheet').locator('[data-id="movefile"], [data-id="renamefile"], [data-id="delete"]').count(), 0)
