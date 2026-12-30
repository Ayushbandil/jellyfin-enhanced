"""Waiting uploads can be deleted on the disk, in the Explorer for example, and leave the library by themselves."""
import os
import shutil
import time
import unittest

import world
from jellyfin import wait_for


class Deleted(unittest.TestCase):
    def test_deleted(self):
        """After deleting the whole folder of an uploader by hand, its files leave the library without a scan, and nothing else does"""
        w = world.W
        if not w.uploads:
            self.skipTest('Uploads are turned off on this server (UploadsPath)')
        delay = w.admin.ask('GET', '/System/Configuration').get('LibraryMonitorDelay') or 60
        # Until Jellyfin has looked at the folder because of the uploads. Otherwise that would find the deleted files too.
        time.sleep(max(0, w.uploaded_at + delay + 15 - time.monotonic()))
        mine = {'Emptied/' + n for n in ('first.jpg', 'New', 'New/second.jpg')}
        before = set(w.listing())
        self.assertLessEqual(mine, before)
        # In one piece, as the Explorer moves a folder to the bin. Jellyfin hears of it only once, and not for each file.
        shutil.move(w.upload_folder('emptied'), os.path.join(w.work, 'bin'))
        self.assertTrue(wait_for(lambda: not mine & set(w.listing()), delay + 60, 2), 'They are still listed')
        self.assertEqual(before - set(w.listing()), mine)
