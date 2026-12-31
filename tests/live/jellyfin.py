"""A small client for the Jellyfin API. Python's standard library only."""
import json
import os
import subprocess
import time
import urllib.error
import urllib.parse
import urllib.request

_opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))


class Answer:
    def __init__(self, status, body, headers):
        self.status, self.body, self.headers = status, body, headers

    @property
    def json(self):
        return json.loads(self.body) if self.body else None

    def __repr__(self):
        return f'HTTP {self.status}: {self.body[:200]!r}'


class Client:
    """Sends requests as one user, with an API key, or signed out (no token)."""

    def __init__(self, url, token=None, user_id=None, name='nobody'):
        self.url, self.token, self.id, self.name = url.rstrip('/'), token, user_id, name

    def request(self, method, path, query=None, json_body=None, form=None, data=None, headers=None):
        authorization = f'MediaBrowser Client="Live tests", Device="Live tests", DeviceId="live-tests-{self.name}", Version="1"'
        if self.token:
            authorization += f', Token="{self.token}"'
        headers = {'Authorization': authorization, **(headers or {})}
        if json_body is not None:
            data, headers['Content-Type'] = json.dumps(json_body).encode(), 'application/json'
        elif form is not None:
            data, headers['Content-Type'] = urllib.parse.urlencode(form).encode(), 'application/x-www-form-urlencoded'
        elif data is not None:
            headers['Content-Type'] = 'application/octet-stream'
        if query:
            path += '?' + urllib.parse.urlencode(query)
        request = urllib.request.Request(self.url + path, data=data, method=method, headers=headers)
        try:
            with _opener.open(request, timeout=120) as r:
                return Answer(r.status, r.read(), r.headers)
        except urllib.error.HTTPError as e:
            return Answer(e.code, e.read(), e.headers)

    def get(self, path, **query):
        return self.request('GET', path, query)

    def ask(self, method, path, **options):
        """Like request, but anything except success is an error."""
        answer = self.request(method, path, **options)
        if not 200 <= answer.status < 300:
            raise AssertionError(f'{method} {path} as {self.name} answered {answer}')
        return answer.json

    def items(self, **query):
        return self.ask('GET', '/Items', query={'userId': self.id, 'fields': 'Path', **query})['Items']

    def names(self, **query):
        return sorted(i['Name'] for i in self.items(**query))


def sign_in(url, name, password, device):
    client = Client(url, name=device)
    answer = client.request('POST', '/Users/AuthenticateByName', json_body={'Username': name, 'Pw': password})
    if answer.status != 200:
        return answer
    return Client(url, answer.json['AccessToken'], answer.json['User']['Id'], device)


def wait_for(check, seconds=60, pause=0.5):
    """Calls check until it returns something true. Returns the last result."""
    end = time.monotonic() + seconds
    while True:
        result = check()
        if result or time.monotonic() > end:
            return result
        time.sleep(pause)


class Ffmpeg:
    """Makes small photos and videos."""

    def __init__(self, path):
        self.path = path

    def _run(self, *arguments):
        subprocess.run([self.path, '-loglevel', 'error', '-y', *arguments], check=True, stdin=subprocess.DEVNULL)

    def photo(self, path, colour='red', size='320x240'):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        self._run('-f', 'lavfi', '-i', f'color={colour}:s={size}', '-frames:v', '1', path)
        return path

    def video(self, path, colour='blue', size='320x240', rate=10, seconds=2):
        os.makedirs(os.path.dirname(path), exist_ok=True)
        self._run('-f', 'lavfi', '-i', f'color={colour}:s={size}:r={rate}', '-t', str(seconds), '-pix_fmt', 'yuv420p', path)
        return path

    def recording(self, path, size, rate, seconds, date):
        """Makes a video with sound and the date when it was recorded, as cameras do."""
        os.makedirs(os.path.dirname(path), exist_ok=True)
        self._run('-f', 'lavfi', '-i', f'testsrc2=s={size}:r={rate}', '-f', 'lavfi', '-i', 'sine=frequency=440', '-t', str(seconds), '-pix_fmt', 'yuv420p', '-metadata', f'creation_time={date}', path)
        return path

    def describe(self, path):
        """What ffmpeg tells about a video, as text."""
        return subprocess.run([self.path, '-hide_banner', '-i', path], stdin=subprocess.DEVNULL, capture_output=True).stderr.decode(errors='replace')

    def repeat(self, source, path, times):
        """Makes a longer video without converting it."""
        self._run('-stream_loop', str(times - 1), '-i', source, '-c', 'copy', path)
        return path
