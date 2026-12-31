# Live tests

These tests use a running Jellyfin server the way people do, through its web address and its web pages, and check what this fork adds:

| Group | What it checks |
| --- | --- |
| `startup` | Jellyfin starts when the transcode drive is missing |
| `downloads` | Download All and selections as one ZIP, what is left out, who is refused, safe deleting of home videos |
| `libraries` | A library inside another library: opening, thumbnails, search, recently added, and nothing from outside |
| `uploads` | Permission, names and contents, HEIC, repeats, resuming, cancelling, limits, moving into the library, lockout |
| `unsynced` | Waiting uploads: their order, the filter, the numbers on folders, the list, and what changes after moving |
| `existing` | The libraries that the server already has, whatever they are. Read only, except for one photo that is uploaded and deleted again |
| `browser` | The web pages at desktop size, at phone size, and as the Android app shows them (simulated) |
| `counts` | The number on folders: with subfolders and waiting uploads, and the same on every page |
| `gallery` | One tap opens photos and home videos in every kind of view, the order, the next video ready in the background, the waiting picture, the buttons, VLC |
| `everywhere` | The same buttons, numbers and gallery in libraries, folders, tabs, search, favorites and playlists |
| `panel` | The libraries in a panel at the side of the page on computers, and in a menu on phones |
| `smooth` | The gallery gets the videos nearby ready, jumps go on quickly, and converted files don't stay behind |
| `deleted` | Waiting uploads that are deleted on the disk leave the library by themselves |
| `memories` | Photos of this day in earlier years, who gets them, hiding and undoing, a missing drive, the guessing game, and their pages |
| `sizes` | Downloading a video in a smaller size: what is offered, the converted file, waiting, cancelling, who is refused, and the window for it |
| `files` | Deleting into Jellyfin Deleted, putting back, erasing, renaming, moving, new folders, who may do it, and the pages |

Nothing in here depends on a certain library, user or folder. The tests ask the server what it has, and make their own libraries, users and files.

## Running

Run it on the computer that Jellyfin runs on. You need Python 3.10 or newer, and for the browser tests `python -m pip install playwright` (on Windows they use the installed Edge).

```
python tests/live/run.py
python tests/live/run.py uploads browser     only these groups
python tests/live/run.py --show-browser      watch the browser
python tests/live/run.py --help              other addresses and folders
```

It asks for the name and password of an administrator, any will do, also one who can't open every library. With that it makes an API key for this run, and deletes the key and signs out at the end. To run it without questions, make an API key in the dashboard and put it in the environment variable `JELLYFIN_TEST_KEY`. Never commit the key.

It ends with `0 failed`, or with a list of what failed. `NOT TESTED` lines say what was skipped and why. The same text is in `last-run.txt` next to `run.py`, which has names of your libraries and is not committed.

## What it does to the server

- It makes six libraries, some users with random passwords, and small files. All their names start with `zz-live-test-`, and all of them are removed at the end, also when a test fails or you press Ctrl+C. While it runs, people who can open every library see the test libraries.
- It also removes the entries of the test files from Jellyfin's database, including those that an earlier run left behind, and checks that none is left. It only touches entries whose files are in the test folder or in the uploads of test users, and are already gone.
- At the end it checks that your libraries, users and their settings are as before, and that no library has fewer items.
- It starts Jellyfin's job "Gather dates for memories", which only reads the list of files. People who can open every library can get test photos as memories until that job runs again at night. Jellyfin's own nightly job also deletes the small files with the memories of the test users.
- It converts a few short test videos, and deletes these files from Jellyfin's cache folder (`video-downloads`) at the end.
- It deletes, renames and moves its own test files. What is left of them in `Jellyfin Deleted` is erased at the end, and the history of files keeps a few lines about them. If the folder `Jellyfin Deleted` did not exist, it stays, empty.
- It never restarts the server and never scans all libraries. The startup test starts a second copy of the installed program with empty data on another port.
- It stops at once if somebody is playing something. Don't start it twice at the same time.
- If the window was closed in the middle, `python tests/live/run.py --clean-up` removes what is left.
- A few small traces stay until Jellyfin cleans them up or for good: entries in the activity log, and the names of the test folder and test uploaders in `uploads.json`.

## Not covered

Mixed libraries, real phones and the real Jellyfin app, VLC itself, how fast large camera files start, the "Allow uploads" box on the dashboard, and unplugging a drive of the live server.

## Adding tests

Add a method with a one line description to one of the `test_*.py` files, or a new file and its name in `GROUPS` in `run.py`. `world.W` has the test libraries, and `W.user('name', ['big'])` makes a signed-in user who is removed at the end. `BrowserTest` in `browser.py` is the start for tests of the web pages, and `GalleryTest` in `gallery.py` for those that open photos and videos.
