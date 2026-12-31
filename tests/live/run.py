"""Tests the running Jellyfin server from the outside, the way people use it. See README.md."""
import argparse
import getpass
import os
import secrets
import shutil
import sys
import time
import traceback
import unittest

sys.dont_write_bytecode = True
HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, HERE)

import world  # noqa: E402
from jellyfin import Client, Ffmpeg, sign_in  # noqa: E402

GROUPS = {'startup': 'test_1_startup', 'downloads': 'test_2_downloads', 'libraries': 'test_3_libraries', 'uploads': 'test_4_uploads',
          'unsynced': 'test_7_unsynced', 'existing': 'test_5_existing', 'browser': 'test_6_browser',
          'counts': 'test_8_counts', 'gallery': 'test_9_gallery', 'everywhere': 'test_10_everywhere', 'panel': 'test_11_panel', 'smooth': 'test_13_smooth', 'deleted': 'test_12_deleted', 'memories': 'test_14_memories', 'sizes': 'test_15_sizes', 'files': 'test_16_files'}
SERVER_DIR = os.path.join(os.environ.get('ProgramFiles', r'C:\Program Files'), 'Jellyfin', 'Server') if os.name == 'nt' else None


class Copy:
    """Shows the output and keeps it in last-run.txt."""

    def __init__(self, screen, file):
        self.screen, self.file = screen, file

    def write(self, text):
        self.screen.write(text)
        self.file.write(text)

    def flush(self):
        self.screen.flush()
        self.file.flush()


class Result(unittest.TestResult):
    """Prints one line per test, with its description."""

    def __init__(self):
        super().__init__()
        self.passed, self.started = 0, 0
        self.bad = []

    def startTest(self, test):
        super().startTest(test)
        self.started = time.monotonic()

    def line(self, word, test, text=''):
        name = test.shortDescription() if isinstance(test, unittest.TestCase) else str(test)
        print(f'{word:<5}{name or test.id()}{text}', flush=True)
        return name or test.id()

    def addSuccess(self, test):
        super().addSuccess(test)
        self.passed += 1
        self.line('PASS', test, f'  ({time.monotonic() - self.started:.1f} s)')

    def bad_line(self, test, details):
        self.bad.append(self.line('FAIL', test))
        details = shorten(details)
        print('       ' + details.strip().replace('\n', '\n       '), flush=True)

    def addFailure(self, test, err):
        super().addFailure(test, err)
        self.bad_line(test, self.failures[-1][1])

    def addError(self, test, err):
        super().addError(test, err)
        self.bad_line(test, self.errors[-1][1])

    def addSkip(self, test, reason):
        super().addSkip(test, reason)
        self.line('SKIP', test, ': ' + reason)


def shorten(details):
    """Leaves the lines of other programs out of an error."""
    lines, is_ours = [], True
    for line in details.splitlines():
        if line.startswith('  File '):
            is_ours = HERE in line
        elif not line.startswith('    '):
            is_ours = True
        if is_ours and set(line.strip()) - set('~^'):
            lines.append(line)
    return '\n'.join(lines)


def get_admin(url):
    """An API key from the environment, or one that an administrator makes for this run by signing in."""
    key = os.environ.get('JELLYFIN_TEST_KEY')
    if key:
        return Client(url, key, name='key'), None
    if not sys.stdin.isatty():
        sys.exit('Set JELLYFIN_TEST_KEY to an API key (Dashboard, API Keys), or run this in a window where you can type.')
    print('Sign in as an administrator of', url, '(nothing is stored)')
    admin = sign_in(url, input('Name: '), getpass.getpass('Password: '), 'administrator')
    if not isinstance(admin, Client):
        sys.exit('The name or password is wrong.' if admin.status == 401 else f'Signing in failed: {admin}')
    if not admin.ask('GET', '/Users/Me')['Policy']['IsAdministrator']:
        admin.request('POST', '/Sessions/Logout')
        sys.exit('This account is not an administrator. Sign in with one, or turn on "Allow this user to manage the server" for it in the dashboard, under Users.')
    # Administrators can be kept out of some libraries. A key is not, so it is the same for all of them.
    name = world.PREFIX + secrets.token_hex(6)
    key = None

    def sign_out():
        if key:
            admin.ask('DELETE', '/Auth/Keys/' + key)
        admin.request('POST', '/Sessions/Logout')
    try:
        admin.ask('POST', '/Auth/Keys', query={'app': name})
        key = next(k['AccessToken'] for k in admin.ask('GET', '/Auth/Keys')['Items'] if k['AppName'] == name)
    except (AssertionError, StopIteration) as e:
        sign_out()
        sys.exit(f'This needs an administrator: {e}')
    return Client(url, key, name='key'), sign_out


def compare(before, after):
    """What changed outside of the test data. More items are fine, somebody can add photos during the tests."""
    changes = [f'{kind}: {name}' for kind in ('libraries', 'users') for name in {**before[kind], **after[kind]} if before[kind].get(name) != after[kind].get(name)]
    return changes + [f'{name} has {after["counts"].get(name)} items, before {count}' for name, count in before['counts'].items() if after['counts'].get(name, 0) < count]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('groups', nargs='*', metavar='group', help='only these: ' + ', '.join(GROUPS))
    parser.add_argument('--url', default='http://127.0.0.1:8096', help='the server (default: %(default)s). It has to run on this computer')
    parser.add_argument('--work', default=os.path.join(os.path.expanduser('~'), 'jellyfin-live-tests'), help='a folder for the test files, outside of your libraries (default: %(default)s)')
    parser.add_argument('--server-dir', default=SERVER_DIR, help='the program folder of Jellyfin (default: %(default)s)')
    parser.add_argument('--ffmpeg', help='ffmpeg (default: the one in the program folder)')
    parser.add_argument('--browser', help='a Chromium browser to use (default: Edge on Windows, otherwise the one of Playwright)')
    parser.add_argument('--show-browser', action='store_true', help='show the browser while it is tested')
    parser.add_argument('--while-in-use', action='store_true', help='also run while somebody is playing something')
    parser.add_argument('--clean-up', action='store_true', help='only remove what a stopped run left behind')
    a = parser.parse_args()
    unknown = set(a.groups) - set(GROUPS)
    if unknown:
        parser.error('unknown group: ' + ', '.join(unknown))

    sys.stdout.reconfigure(errors='replace')  # Names that an old console can't show
    installed = os.path.join(a.server_dir or '', 'ffmpeg.exe')
    ffmpeg = a.ffmpeg or (installed if os.path.exists(installed) else shutil.which('ffmpeg'))
    if not ffmpeg:
        sys.exit('ffmpeg was not found. Give it with --ffmpeg')

    admin, sign_out = get_admin(a.url)
    try:
        answer = admin.get('/System/Info')
        if answer.status != 200:
            sys.exit(f'The server does not accept the key: {answer}')
        print(f"Jellyfin {answer.json['Version']} at {a.url}")
        work = os.path.abspath(a.work)
        if a.clean_up:
            problems = []
            world.remove_leftovers(admin, work, admin.ask('GET', '/System/Configuration').get('UploadsPath'), problems, lambda name: True)
            print('\n'.join(problems) or 'Nothing of the tests is left.')
            return bool(problems)
        playing = [s.get('UserName') for s in admin.ask('GET', '/Sessions') if s.get('NowPlayingItem')]
        if playing and not a.while_in_use:
            sys.exit('Somebody is playing something: ' + ', '.join(map(str, playing)) + '. Try again later, or add --while-in-use')
        with open(os.path.join(HERE, 'last-run.txt'), 'w', encoding='utf-8') as file:
            screen, sys.stdout = sys.stdout, Copy(sys.stdout, file)
            try:
                print(time.strftime('%Y-%m-%d %H:%M'), 'Jellyfin', answer.json['Version'])
                return run(a, admin, ffmpeg, work)
            except Exception:
                traceback.print_exc(file=sys.stdout)
                return 1
            finally:
                sys.stdout = screen
    finally:
        if sign_out:
            sign_out()


def run(a, admin, ffmpeg, work):
    started, result = time.monotonic(), Result()
    w = world.W = world.World(admin, Ffmpeg(ffmpeg), work, a.server_dir)
    w.browser, w.show_browser = a.browser, a.show_browser
    w.check_folder()
    before, is_built = w.snapshot(), False
    print('Making the test libraries. People who can open every library see them until the end.', flush=True)
    try:
        w.build()
        is_built = True
        for group, module in GROUPS.items():
            if not a.groups or group in a.groups:
                print(f'\n{group.capitalize()}', flush=True)
                unittest.defaultTestLoader.loadTestsFromName(module).run(result)
    except KeyboardInterrupt:
        result.bad.append('stopped with Ctrl+C')
    finally:
        print('\nCleaning up', flush=True)
        problems = w.remove()
        problems += compare(before, w.snapshot())
        if problems:
            result.bad.append('The server is as it was before')
        print('FAIL The server is as it was before\n       ' + '\n       '.join(problems) if problems else 'PASS The test data is gone, and your libraries and users are as before', flush=True)
        if not is_built:
            print('The tests did not run.')
    minutes, seconds = divmod(round(time.monotonic() - started), 60)
    print(f'\n{result.passed} passed, {len(result.bad)} failed, {len(result.skipped)} skipped in {minutes} min {seconds} s')
    for name in result.bad:
        print('  FAILED:', name)
    for test, reason in result.skipped:
        print('  NOT TESTED:', getattr(test, 'shortDescription', lambda: None)() or test, '-', reason)
    return bool(result.bad) or not is_built


if __name__ == '__main__':
    sys.exit(main())
