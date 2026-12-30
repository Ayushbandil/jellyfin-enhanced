"""A library whose folder is inside another library works for users who can only open the inner one."""
import unittest

import world

INSIDE = ['Trip/IMG_1.jpg', 'Trip/IMG_10.jpg', 'Trip/clip.mp4', 'Trip/Sub/deep.jpg', 'Trip/Sub/IMG_1.jpg']
OUTSIDE = ['Trip2/sibling.jpg', 'Trip2', 'Other/secret.jpg', 'Other']


class NestedLibraries(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.w = world.W
        cls.all = cls.w.listing()
        cls.inner = cls.w.user('inner', ['small'])
        cls.outer = cls.w.user('outer', ['big'])
        cls.nothing = cls.w.user('nothing', [])

    def check(self, user, path, allowed):
        item, expected = self.all[path], 200 if allowed else 404
        self.assertEqual(user.get(f"/Users/{user.id}/Items/{item['Id']}").status, expected, f'{user.name} opens {path}')
        if not item.get('IsFolder'):
            status = user.get(f"/Items/{item['Id']}/Download").status
            self.assertTrue(status == 200 if allowed else status >= 400, f'{user.name} downloads {path}: {status}')

    def test_browse(self):
        """The folders of the inner library are not blank"""
        top = self.inner.items(parentId=self.w.libraries['small'])
        self.assertEqual({self.w.short(i['Path']) for i in top}, {'Trip/IMG_1.jpg', 'Trip/IMG_10.jpg', 'Trip/clip.mp4', 'Trip/Sub'})
        self.assertEqual(self.inner.names(parentId=self.all['Trip/Sub']['Id']), ['IMG_1', 'deep'])

    def test_open(self):
        """Its photos and videos open, download and have thumbnails"""
        for path in INSIDE + ['Trip/Sub']:
            self.check(self.inner, path, True)
        answer = self.inner.get(f"/Items/{self.all['Trip/Sub/deep.jpg']['Id']}/Images/Primary", maxWidth=100)
        self.assertEqual((answer.status, answer.headers.get('Content-Type', '')[:6]), (200, 'image/'))

    def test_closed(self):
        """Everything outside the inner library stays closed"""
        for path in OUTSIDE:
            self.check(self.inner, path, False)
        for path in OUTSIDE + INSIDE:
            self.check(self.nothing, path, False)
            self.check(self.outer, path, True)
        self.assertEqual(self.inner.get(f"/Users/{self.inner.id}/Items/{self.w.libraries['big']}").status, 404)

    def test_lists(self):
        """Lists of everything show the inner library, and nothing from outside"""
        mine = {self.all[p]['Id'] for p in INSIDE}
        # Public playlists of other people can be in the list, their files can't
        files = lambda user, types, **query: {i['Id'] for i in user.items(recursive='true', mediaTypes=types, **query) if i['Type'] != 'Playlist'}
        self.assertEqual(files(self.inner, 'Photo,Video'), mine)
        self.assertEqual(files(self.inner, 'Photo,Video', parentId=self.w.libraries['small']), mine)
        self.assertEqual(files(self.nothing, 'Photo,Video,Audio,Book'), set())

    def test_search(self):
        """Search finds the inner library's files, and nothing from outside"""
        for term, found in (('deep', ['deep']), ('secret', []), ('sibling', [])):
            self.assertEqual(self.inner.names(recursive='true', searchTerm=term), found)
            hints = self.inner.ask('GET', '/Search/Hints', query={'searchTerm': term, 'userId': self.inner.id})['SearchHints']
            self.assertEqual([h['Name'] for h in hints], found)
        self.assertEqual(self.outer.names(recursive='true', searchTerm='secret'), ['secret'])

    def test_recently_added(self):
        """Recently added shows the inner library, and nothing from outside"""
        for query in ({}, {'parentId': self.w.libraries['small']}):
            names = {i['Name'] for i in self.inner.ask('GET', '/Items/Latest', query={'userId': self.inner.id, 'limit': 50, 'groupItems': 'false', **query})}
            self.assertIn('deep', names)
            self.assertFalse(names & {'secret', 'sibling'}, names)
        answer = self.inner.get('/Items/Latest', userId=self.inner.id, parentId=self.w.libraries['big'], groupItems='false', limit=200)
        self.assertTrue(answer.status >= 400 or not {i['Name'] for i in answer.json} & {'secret', 'sibling'}, answer)
