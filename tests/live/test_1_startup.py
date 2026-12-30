"""Jellyfin runs, and it also starts when the drive for transcoding is missing."""
import os
import shutil
import socket
import string
import subprocess
import tempfile
import unittest

import world
from jellyfin import Client, wait_for


def missing_drive():
    if os.name != 'nt':
        return '/proc/no-such-drive/transcodes'
    letter = next(c for c in reversed(string.ascii_uppercase) if not os.path.exists(c + ':\\'))
    return letter + ':\\Jellyfin Transcode'


class Startup(unittest.TestCase):
    def test_1_live_server_is_healthy(self):
        """The live server is healthy"""
        self.assertEqual(Client(world.W.url).get('/health').body, b'Healthy')

    def test_2_missing_transcode_drive(self):
        """The installed program starts when the transcode drive is missing (a second, separate copy with empty data)"""
        folder = world.W.server_dir
        program = next(([p] if p.endswith('.exe') else ['dotnet', p] for p in (os.path.join(folder or '', n) for n in ('jellyfin.exe', 'jellyfin.dll')) if folder and os.path.exists(p)), None)
        if not program:
            self.skipTest('The program folder of Jellyfin was not found. Give it with --server-dir')
        with socket.socket() as s:
            s.bind(('127.0.0.1', 0))
            port = s.getsockname()[1]
        data, transcodes = tempfile.mkdtemp(prefix='jellyfin-startup-test-'), missing_drive()
        os.makedirs(os.path.join(data, 'config'))
        for name, root, settings in [
                ('network', 'NetworkConfiguration', f'<InternalHttpPort>{port}</InternalHttpPort><PublicHttpPort>{port}</PublicHttpPort><AutoDiscovery>false</AutoDiscovery>'
                                                    '<EnableRemoteAccess>false</EnableRemoteAccess><LocalNetworkAddresses><string>127.0.0.1</string></LocalNetworkAddresses>'),
                ('encoding', 'EncodingOptions', f'<TranscodingTempPath>{transcodes}</TranscodingTempPath><EncoderAppPath>{world.W.ffmpeg.path}</EncoderAppPath>')]:
            with open(os.path.join(data, 'config', name + '.xml'), 'w', encoding='utf-8') as f:
                f.write(f'<?xml version="1.0" encoding="utf-8"?><{root}>{settings}</{root}>')
        # Its own folders for everything, so it can't touch the data of the live server
        folders = [x for n in ('data', 'cache', 'config', 'log') for x in (f'--{n}dir', os.path.join(data, n))]
        environment = {k: v for k, v in os.environ.items() if not k.upper().startswith('JELLYFIN_')}
        output = open(os.path.join(data, 'output.txt'), 'wb')
        process = subprocess.Popen([*program, '--nowebclient', *folders], stdout=output, stderr=subprocess.STDOUT, stdin=subprocess.DEVNULL, env=environment)
        try:
            client = Client(f'http://127.0.0.1:{port}')

            def is_ready():
                if process.poll() is not None:
                    return True
                try:
                    return client.get('/health').body == b'Healthy' and client.get('/System/Info/Public').status == 200
                except OSError:
                    return False
            self.assertTrue(wait_for(is_ready, 120), 'It did not start within two minutes')
            with open(os.path.join(data, 'output.txt'), encoding='utf-8', errors='replace') as f:
                log = f.read()
            self.assertIsNone(process.poll(), 'It stopped while starting:\n' + log[-1500:])
            self.assertIn('is unavailable. Using', log, 'It did not notice that the drive is missing')
            with open(os.path.join(data, 'config', 'encoding.xml'), encoding='utf-8') as f:
                self.assertIn(transcodes, f.read(), 'The setting has to stay, for when the drive is back')
        finally:
            process.kill()
            process.wait(30)
            output.close()
            shutil.rmtree(data, ignore_errors=True)
