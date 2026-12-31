"""Memories: photos and videos of earlier years, by the dates and titles in folder and file names."""
import datetime
import os
import re
import unittest

from browser import BrowserTest
from jellyfin import wait_for

COUNTER = '.slideshowCounter'


def years_before(day, years):
    return day.replace(year=day.year - years)


class Memories(BrowserTest):
    user = 'memories'

    @classmethod
    def setUpClass(cls):
        super().setUpClass()
        w = cls.w
        if w.admin.get('/Memories').status == 404 and not cls.jobs():
            raise unittest.SkipTest('This version has no memories')
        cls.today = datetime.date.today()
        if (cls.today.month, cls.today.day) == (2, 29):
            cls.today -= datetime.timedelta(1)
        cls.last, cls.before = years_before(cls.today, 1), years_before(cls.today, 2)
        cls.photo = w.ffmpeg.photo(os.path.join(w.source, 'remembered.jpg'), 'teal', '1600x1200')
        cls.root = os.path.join(w.media, w.name('memories'))
        cls.add('memories', f'{cls.last:%Y-%m} Zz Remembered', [f'IMG_{cls.last:%Y%m%d}_1{n}0000.jpg' for n in range(5)] + [f'Screenshot_{cls.last:%Y%m%d}-150000.jpg'])
        cls.add('memories', f'{cls.before:%Y-%m} Zz Second Time', [f'IMG_{cls.before:%Y%m%d}_1{n}0000.jpg' for n in range(4)])
        # The game needs a few events and months to choose from
        for n, name in enumerate(('Third', 'Fourth', 'Fifth')):
            month = cls.before.replace(day=1) - datetime.timedelta(70 * (n + 1))
            cls.add('memories', f'{month:%Y-%m} Zz {name}', [f'IMG_{month:%Y%m}05_1{i}0000.jpg' for i in range(4)])
        cls.add('secrets', f'{cls.last:%Y-%m} Zz Secret', [f'IMG_{cls.last:%Y%m%d}_1{n}3000.jpg' for n in range(4)])
        for label, files in (('memories', 22), ('secrets', 4)):
            w.add_library(label, os.path.join(cls.root, label), 'homevideos')
            w.refresh(label)
            user = w.user(label, [label])
            if not wait_for(lambda: len(user.items(recursive='true', includeItemTypes='Photo', parentId=w.libraries[label])) == files, 60):
                raise AssertionError('Jellyfin did not list the photos within a minute')
        # Its own library, because the visits to one place make a question of their own
        months = [cls.before.replace(day=1) - datetime.timedelta(n) for n in (900, 500, 100)]
        for n, month in enumerate(months):
            cls.add('visits', f'{month:%Y-%m} Zz Lake Visit#{n + 1}', [f'IMG_{month:%Y%m}1{n}_1{i}0000.jpg' for i in range(4)])
        for name, days in (('Museum', 700), ('Beach', 300)):
            month = cls.before.replace(day=1) - datetime.timedelta(days)
            cls.add('visits', f'{month:%Y-%m} Zz {name}', [f'IMG_{month:%Y%m}05_1{i}0000.jpg' for i in range(4)])
        # Folders with nothing but a date have no title, and must not break the question
        for days in (200, 600):
            month = cls.before.replace(day=1) - datetime.timedelta(days)
            cls.add('visits', f'{month:%Y-%m}', [f'IMG_{month:%Y%m}07_1{i}0000.jpg' for i in range(4)])
        w.add_library('visits', os.path.join(cls.root, 'visits'), 'homevideos')
        w.refresh('visits')
        user = w.user('visits', ['visits'])
        if not wait_for(lambda: len(user.items(recursive='true', includeItemTypes='Photo', parentId=w.libraries['visits'])) == 28, 60):
            raise AssertionError('Jellyfin did not list the photos within a minute')
        cls.gather()

    @classmethod
    def add(cls, library, folder, names):
        for name in names:
            cls.w.put(cls.photo, os.path.join(cls.root, library, folder, name))

    @classmethod
    def jobs(cls):
        return {t['Key']: t for t in cls.w.admin.ask('GET', '/ScheduledTasks') if t['Key'].endswith('Memories')}

    @classmethod
    def gather(cls):
        """Runs the nightly job now. It only reads the list of files."""
        ended = lambda: (cls.jobs()['GatherMemories'].get('LastExecutionResult') or {}).get('EndTimeUtc')
        old, job = ended(), cls.jobs()['GatherMemories']
        cls.w.admin.ask('POST', '/ScheduledTasks/Running/' + job['Id'])
        if not wait_for(lambda: ended() != old, 120):
            raise AssertionError('Gathering dates did not end within two minutes')
        assert cls.jobs()['GatherMemories']['LastExecutionResult']['Status'] == 'Completed'

    def memories(self, label='memories'):
        return self.w.users[label].ask('GET', '/Memories', query={'date': self.today.isoformat()})['Memories']

    def titles(self, label='memories'):
        return [m.get('Title') for m in self.memories(label)]

    def hidden(self, method, kind, key, label='memories'):
        options = {'json_body': {'Type': kind, 'Key': key}} if method == 'POST' else {'query': {'type': kind, 'key': key}}
        return self.w.users[label].request(method, '/Memories/Hidden', **options).status

    def test_1_dates(self):
        """This day in the last two years shows up with the titles of the folders, without screenshots"""
        found = [(m['Kind'], m.get('Title'), m['Start'], len(m['ItemIds'])) for m in self.memories()]
        self.assertEqual(found[:2], [('OnThisDay', 'Zz Remembered', self.last.isoformat(), 5), ('OnThisDay', 'Zz Second Time', self.before.isoformat(), 4)])

    def test_2_access(self):
        """Memories, titles and pictures only go to people who can open the library"""
        self.assertEqual(set(self.titles('secrets')), {'Zz Secret'})
        self.assertNotIn('Zz Secret', self.titles())
        cover = self.memories('secrets')[0]['CoverId']
        self.assertEqual([self.w.users[u].get(f'/Memories/Cover/{cover}').status for u in ('secrets', 'memories')], [200, 404])
        self.assertEqual(self.hidden('POST', 'Item', cover), 404)
        nobody = type(self.w.admin)(self.w.url)
        self.assertEqual([nobody.get(p).status for p in ('/Memories', '/Memories/Hidden', f'/Memories/Cover/{cover}')], [401] * 3)

    def test_3_hide(self):
        """Hiding a date or a photo works at once, and can be undone"""
        day, photo = self.last.isoformat(), self.memories()[1]['ItemIds'][0]
        for kind, key in (('Date', day), ('Item', photo)):
            self.addCleanup(self.hidden, 'DELETE', kind, key)
        self.assertEqual((self.hidden('POST', 'Date', day), self.hidden('POST', 'Item', photo)), (204, 204))
        after = self.memories()
        self.assertEqual((after[0]['Title'], len(after[0]['ItemIds'])), ('Zz Second Time', 3))
        self.assertFalse([m for m in after if m['Kind'] == 'OnThisDay' and m['Start'] == day])
        self.hidden('DELETE', 'Date', day)
        self.hidden('DELETE', 'Item', photo)
        self.assertEqual([len(m['ItemIds']) for m in self.memories()[:2]], [5, 4])

    def test_4_unplugged(self):
        """Without the drive its memories are left out without an error, and come back with it"""
        folder = os.path.join(self.root, 'memories')
        os.rename(folder, folder + ' unplugged')
        try:
            self.assertEqual(self.memories(), [])
        finally:
            os.rename(folder + ' unplugged', folder)
        self.assertEqual(self.titles()[:2], ['Zz Remembered', 'Zz Second Time'])

    def game(self, method='GET', number='', label='memories', **options):
        return self.w.users[label].request(method, f'/Memories/Game{number}', **options)

    def test_5_game(self):
        """The guessing game always has 3 or 4 options, says nothing before the guess, only uses the user's own titles, and counts the first guess"""
        game = self.game().json
        questions = game['Questions']
        # A question or one like it doesn't come twice in a round, and none is about the photos of the others
        self.assertEqual((len(questions), game['Count']), (5, 5))
        self.assertEqual(len({question['Kind'] for question in questions}), 5)
        self.assertFalse([question for question in questions if question['IsFinale']])
        titles = {'Zz Remembered', 'Zz Second Time', 'Zz Third', 'Zz Fourth', 'Zz Fifth'}
        for question in questions:
            options = question.get('Options')
            self.assertIn(len(options) if options else question['PhotoCount'] - question['Lead'], (3, 4))
            self.assertIsNone(question.get('Answer'))
            self.assertLessEqual({o['Title'] for o in options or [] if o.get('Title')} | {question.get('Subject') if question['Kind'] != 'OddYear' else None}, titles | {None})
        self.assertEqual(self.game(label='secrets').json['Questions'], [])
        self.assertEqual((self.game(number='/0/Photo').status, self.game(number='/0/Photo', label='secrets').status), (200, 404))
        self.assertEqual(self.game('POST', '/0', json_body={'Option': 9, 'Stage': 0}).status, 400)
        # A guess for a question that is gone, for example from another device, does not count
        self.assertIsNone(self.game('POST', '/0?key=0123456789abcdef', json_body={'Option': 0, 'Stage': 0}).json['Questions'][0].get('Answer'))
        # The kinds of questions are random, so take the first one with this help
        n = next(i for i, question in enumerate(questions) if 'Drop' in question['Help'])
        dropped = self.game('POST', f'/{n}/Help/Drop').json['Questions'][n]['Dropped']
        choice = next(i for i in range(4) if i != dropped)
        first = self.game('POST', f'/{n}', json_body={'Option': choice, 'Stage': 0}).json['Questions'][n]
        answer = first['Answer']
        self.assertNotEqual(answer['CorrectOption'], dropped)
        # A near miss on a date still gives 3 points
        self.assertIn(answer['Points'], (8,) if answer['CorrectOption'] == choice else (0, 3))
        if first['Kind'] in ('Trip', 'Zoomed'):
            self.assertEqual(answer['Stories'][0]['Title'], first['Options'][answer['CorrectOption']]['Title'])
        self.assertEqual(self.game('POST', f'/{n}', json_body={'Option': (choice + 1) % 4, 'Stage': 0}).json['Questions'][n]['Answer'], answer)
        # Everyone who played is on the leaderboard, with nothing but a name and points
        scores = self.w.users['memories'].request('GET', '/Memories/Scores').json
        self.assertEqual({frozenset(score) for score in scores}, {frozenset({'Name', 'Points', 'IsMe'})})
        self.assertEqual([score['Points'] for score in scores if score['IsMe']], [answer['Points']])

    def check_heart(self, p):
        """The heart in the gallery makes a photo a favorite of this user, and takes it back."""
        favorites = lambda: self.w.users['memories'].items(recursive='true', filters='IsFavorite', includeItemTypes='Photo')
        for count, pressed in ((1, 'true'), (0, 'false')):
            if not p.visible('.btnFavorite').count():
                size = p.page.viewport_size
                p.page.touchscreen.tap(size['width'] / 2, size['height'] * .35) if p.phone else p.page.mouse.move(size['width'] / 2 + count, 300)
            p.press('.btnFavorite')
            p.page.wait_for_selector(f'.btnFavorite[aria-pressed="{pressed}"]', state='attached')
            self.assertTrue(wait_for(lambda: len(favorites()) == count, 5), 'The server has not saved it')

    def check_pages(self, p):
        card = lambda title: p.page.locator('.page:not(.hide) .memoryCard', has_text=title)
        p.page.wait_for_selector('.memoriesRow .memoryImage')
        p.press(card('Zz Remembered').locator('.memoryButton'))
        p.page.wait_for_function(f"() => /^1 . 5$/.test(document.querySelector('{COUNTER}')?.textContent.trim())")
        self.check_heart(p)
        p.page.go_back()
        p.page.wait_for_selector('.slideshowDialog', state='detached')
        p.page.wait_for_timeout(700)
        p.press(p.page.locator('.memoriesRow .sectionTitleContainer a'))
        p.page.wait_for_selector('.memoriesGrid .memoryCard')
        p.page.wait_for_timeout(700)
        p.press(card('Zz Remembered').locator('.memoryMenu'))
        p.choose('Hide "Zz Remembered"')
        again = p.page.locator('.memoriesHiddenItem', has_text=re.compile('^Zz Remembered')).locator('button')
        again.wait_for()
        card('Zz Remembered').first.wait_for(state='detached')
        p.press(again)
        card('Zz Remembered').first.wait_for()

    def test_6_desktop(self):
        """Desktop: a memory on the home page opens its photos, and hiding and undoing work on the Memories page"""
        self.check_pages(self.desktop())

    def test_7_phone(self):
        """Phone: a memory on the home page opens its photos, and hiding and undoing work on the Memories page"""
        self.check_pages(self.phone())

    def test_8_play(self):
        """Phone: a round of the game goes from the first photo to the points"""
        p = self.phone()
        p.page.goto(self.w.url + '/web/#/memories')
        p.press('.memoryGameBanner a')
        while True:
            p.page.wait_for_selector('.memoryGameResult, .memoryGameAnswer, .memoryGameOption:not(:disabled)')
            p.page.wait_for_timeout(300)
            if p.page.locator('.memoryGameResult').count():
                break
            answered = p.page.locator('.memoryGameAnswer').count()
            sorting = p.page.locator('.memoryGameSort').count()
            p.press(p.page.locator('.memoryGameAnswer button:last-child' if answered else '.memoryGamePanel .main' if sorting else '.memoryGameOption:not(:disabled)'))
            p.page.wait_for_timeout(300)
        questions = self.game().json
        points = sum(q['Answer']['Points'] for q in questions['Questions'])
        self.assertRegex(p.page.locator('.memoryGameResult').inner_text(), rf'^{points}\s+of 50 points')
        if points:  # Nobody is on the leaderboard before the first point
            p.page.locator('.memoryGameResult .memoryGameScores').wait_for()
        self.assertEqual((questions['Streak'], questions['Points']), (1, points))
        # Keep playing: two errors of the server only show a waiting sign, and then it goes on
        tries = []

        def fail_twice(route):
            if route.request.method != 'POST':
                return route.continue_()
            tries.append(route)
            return route.fulfill(status=500, body='') if len(tries) < 3 else route.continue_()
        p.page.route(re.compile(r'/Memories/Game(\?|$)'), fail_twice)
        p.press('.memoryGameResult .main')
        p.page.wait_for_selector('.memoryGameResult .main[aria-busy="true"] .memoryGameSpinner')
        p.page.wait_for_selector('.memoryGame:not(.memoryGameResult) .memoryGameNumber')
        self.assertNotEqual(self.game().json['Id'], questions['Id'])
        self.assertEqual((len(tries), p.page.locator('.toast').count()), (3, 0))

    def test_9_saved_by_an_older_version(self):
        """Phone: the Memories page works on a phone that has saved the game of an older version"""
        p = self.phone()
        p.page.goto(self.w.url + '/web/#/memories')
        p.page.wait_for_selector('.memoryGameBanner')
        change = """() => new Promise((resolve, reject) => { const open = indexedDB.open('keyval-store'); open.onerror = reject; open.onsuccess = () => {
            const store = open.result.transaction('keyval', 'readwrite').objectStore('keyval'), get = store.get('jellyfin-query-cache');
            get.onerror = reject;
            get.onsuccess = () => {
                const games = (get.result?.clientState.queries || []).filter(q => /^MemoryGame\\d*$/.test(q.queryKey[2]) && q.state.data?.Questions?.length);
                for (const q of games) {
                    q.queryKey[2] = 'MemoryGame';
                    q.queryHash = JSON.stringify(q.queryKey);
                    q.state.dataUpdatedAt = Date.now();
                    delete q.state.data.Count;
                    for (const question of q.state.data.Questions) ['Key', 'Lead', 'Wording'].forEach(name => delete question[name]);
                }
                store.put(get.result, 'jellyfin-query-cache').onsuccess = () => { open.result.close(); resolve(games.length); };
            }; }; })"""
        p.page.wait_for_timeout(2500)  # The page saves what it got after a second
        self.assertEqual(p.page.evaluate(change), 1, 'The page has not saved the game')
        p.page.goto('about:blank')
        p.page.goto(self.w.url + '/web/#/memories')
        p.page.wait_for_timeout(5000)
        self.assertNotIn('TypeError', p.page.locator('body').inner_text())
        p.press('.memoryGameBanner a')
        p.page.wait_for_selector('.memoryGameOption')

    def test_9_late_reply(self):
        """Phone: a reply of the server that comes after an answer doesn't bring the same question back"""
        p, late = self.phone(), []
        p.page.goto(self.w.url + '/web/#/memories/game')
        p.page.wait_for_selector('.memoryGameResult, .memoryGameOption:not(:disabled), .memoryGameSort')
        if p.page.locator('.memoryGameResult').count():
            p.press('.memoryGameResult .main')
        p.page.wait_for_selector('.memoryGame:not(.waiting):not(.memoryGameResult)')
        p.page.route(re.compile(r'/Memories/Game(\?|$)'), lambda route: late.append((route, route.fetch())))
        # The phone was away for more than a minute, so the page asks for the round again
        p.page.evaluate("""() => { const now = Date.now.bind(Date); Date.now = () => now() + 61000;
            window.dispatchEvent(new Event('visibilitychange')); document.dispatchEvent(new Event('visibilitychange', { bubbles: true })); }""")
        p.page.wait_for_timeout(700)
        self.assertTrue(late, 'The page did not ask again')
        p.press(p.page.locator('.memoryGamePanel .main' if p.page.locator('.memoryGameSort').count() else '.memoryGameOption:not(:disabled)'))
        p.page.wait_for_selector('.memoryGame.answered')
        for route, response in late:
            try:
                route.fulfill(response=response)
            except Exception:  # The page does not wait for it any more
                pass
        p.page.wait_for_timeout(1000)
        self.assertTrue(p.page.locator('.memoryGame.answered').count(), 'The same question is back')

    def test_10_visits(self):
        """Desktop: photos of three visits to a place change places by dragging and by clicking, and every right one gives points"""
        guess = lambda question: {'Option': 0, 'Stage': 0, **({'Order': list(range(question['PhotoCount']))} if question['Kind'] == 'Visits' else {})}
        def play():
            """Plays until the open question is about visits, because the kinds are random"""
            for _ in range(100):
                questions = self.game(label='visits').json['Questions']
                n = next((n for n, question in enumerate(questions) if not question.get('Answer')), None)
                if n is None:
                    self.assertEqual(self.game('POST', label='visits').status, 200)
                elif questions[n]['Kind'] == 'Visits':
                    return n, questions[n]
                else:
                    self.assertEqual(self.game('POST', f'/{n}', 'visits', json_body=guess(questions[n])).status, 200)
        if not play():
            self.skipTest('This version has no question about visits')
        n, question = play()
        self.assertEqual((question['Subject'], [v['Visit'] for v in question['Visits']], question.get('Options')), ('Zz Lake', [1, 2, 3], None))
        self.assertNotIn('Order', str(question))
        for order in (None, [0, 1], [0, 0, 1], [0, 1, 3]):
            self.assertEqual(self.game('POST', f'/{n}', 'visits', json_body={'Option': 0, 'Stage': 0, 'Order': order}).status, 400)
        p = self.desktop('visits')
        p.page.goto(self.w.url + '/web/#/memories/game')
        photo = lambda slot: p.page.locator(f'.memoryGameSort button.slot{slot}')
        photo(2).wait_for()
        p.page.wait_for_function("() => [...document.querySelectorAll('.memoryGameSort .memoryImage')].filter(i => i.naturalWidth).length === 3")
        shown = lambda: [int(photo(slot).get_attribute('value')) for slot in range(3)]
        middle = lambda slot: (lambda b: (b['x'] + b['width'] / 2, b['y'] + b['height'] / 2))(photo(slot).bounding_box())
        p.page.wait_for_timeout(500)
        self.assertEqual(shown(), [0, 1, 2])
        p.page.mouse.move(*middle(0))
        p.page.mouse.down()
        p.page.mouse.move(*middle(1), steps=5)
        p.page.mouse.move(*middle(2), steps=5)
        p.page.mouse.up()
        self.assertEqual(shown(), [2, 1, 0])
        photo(0).click()
        photo(1).click()
        self.assertEqual(shown(), [1, 2, 0])
        p.page.locator('.memoryGamePanel .main').click()
        p.page.wait_for_selector('.memoryGameAnswer')
        answer = self.game(label='visits').json['Questions'][n]['Answer']
        right = sum(a == b for a, b in zip([1, 2, 0], answer['CorrectOrder']))
        self.assertEqual((answer['Order'], answer['Points']), ([1, 2, 0], 10 if right == 3 else 2 * right))
        # The photos stay where they are, each with its mark
        self.assertEqual((shown(), p.page.locator('.memoryGameSort button.right').count()), ([1, 2, 0], right))
        # In the order of the visits, the days are 10, 11 and 12
        self.assertEqual([datetime.datetime.fromisoformat(answer['Stories'][i]['Start'][:10]).day for i in answer['CorrectOrder']], [10, 11, 12])
