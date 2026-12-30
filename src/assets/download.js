/*
 * Phones save files from this page. The Android app opens it in the browser, because the app can't save files where the gallery finds them.
 *
 * With "Ask where to save files" on, Chrome for Android asks for the name of every download, but it only knows one question at a time:
 * when another download starts before the answer, the file of the open question is never saved. A page can't see the question, so
 * this page starts several files at once only after the user said that the browser doesn't ask.
 */
(function () {
    'use strict';

    // The part after the # is not sent to the server
    const params = new URLSearchParams(window.location.hash.slice(1));
    // Don't keep the sign-in in the address
    window.history.replaceState(null, '', window.location.pathname);

    const token = params.get('token');
    const ids = (params.get('ids') || '').split(',').filter(function (id) {
        return /^[\da-f-]{32,36}$/i.test(id);
    });
    const ASKS_KEY = 'downloadAsksForName';
    /** Chrome drops downloads when more than about 10 start in a second. */
    const INTERVAL_MS = 500;
    /** The time that the browser gets to show its question after the server answered. */
    const QUESTION_MS = 1500;

    const text = document.getElementById('text');
    if (!token || !ids.length) {
        text.textContent = 'This page has no list of files, for example because it was reloaded. '
            + 'Go back to Jellyfin, select the files again and choose Download.';
        return;
    }

    const hint = document.getElementById('hint');
    const query = '?ApiKey=' + encodeURIComponent(token);
    let failed = 0;

    function getAsks() {
        try {
            return window.localStorage.getItem(ASKS_KEY);
        } catch {
            return null;
        }
    }

    function setAsks(value) {
        try {
            window.localStorage.setItem(ASKS_KEY, value);
        } catch {
            // The page asks again next time
        }
    }

    function setButton(id, label, action) {
        const button = document.getElementById(id);
        button.hidden = !label;
        button.disabled = false;
        button.textContent = label || '';
        button.onclick = action || null;
    }

    function show(message, hintText, main, other) {
        text.textContent = message;
        hint.textContent = hintText || '';
        hint.hidden = !hintText;
        setButton('main', main?.[0], main?.[1]);
        setButton('other', other?.[0], other?.[1]);
    }

    function wait(ms) {
        return new Promise(function (resolve) {
            setTimeout(resolve, ms);
        });
    }

    function getUrl(index) {
        return '../../Items/' + ids[index] + '/Download' + query;
    }

    function startFile(index) {
        const link = document.createElement('a');
        link.href = getUrl(index);
        link.download = '';
        document.body.appendChild(link);
        link.click();
        link.remove();
    }

    /** Waits until the server has the file ready, because a sleeping disk would delay the browser's question. */
    async function isReady(index) {
        try {
            const response = await fetch(getUrl(index), { headers: { Range: 'bytes=0-0' } });
            await response.body?.cancel();
            return response.ok;
        } catch {
            return false;
        }
    }

    /** Starts one file, and returns when the browser had the time to ask for its name. */
    async function saveFile(index) {
        if (!await isReady(index)) {
            failed++;
            return false;
        }

        startFile(index);
        await wait(QUESTION_MS);
        return true;
    }

    function getFailedText() {
        if (!failed) return '';
        return ' ' + (failed === 1 ? '1 file' : failed + ' files') + ' could not be saved, because the server did not send it.';
    }

    function saveZip() {
        const form = document.createElement('form');
        form.method = 'post';
        form.action = '../../Items/Download/Zip' + query;
        const input = document.createElement('input');
        input.type = 'hidden';
        input.name = 'ids';
        input.value = ids.join(',');
        form.appendChild(input);
        document.body.appendChild(form);
        form.submit();
        form.remove();
        show('The ZIP file is being saved in Downloads. Then you can go back.', '', null, [ 'Download again', saveZip ]);
    }

    async function saveAll(first) {
        setAsks('no');
        for (let i = first; i < ids.length; i++) {
            show('Starting download ' + (i + 1) + ' of ' + ids.length + '.' + (ids.length > 100 ? ' Keep this page open.' : ''));
            startFile(i);
            await wait(INTERVAL_MS);
        }

        show(
            (failed ? 'The other files' : 'Your ' + ids.length + ' files') + ' are being saved in Downloads. Then you can go back.' + getFailedText(),
            'If the browser asks to download multiple files, choose Allow. It asks only once.',
            null,
            [ 'It asked for a file name', function () {
                setAsks('yes');
                showChoice(0);
            } ]
        );
    }

    /** Saves the next file only after a tap, which is not possible while the browser's question is open. */
    async function saveNext(index) {
        const button = document.getElementById('main');
        button.disabled = true;
        setButton('other');
        hint.hidden = true;
        text.textContent = 'Saving file ' + (index + 1) + ' of ' + ids.length + '.';
        await saveFile(index);
        showNext(index + 1);
    }

    function showNext(index) {
        if (index >= ids.length) {
            show('That was the last file. You can go back now.' + getFailedText());
            return;
        }

        show(
            index + ' of ' + ids.length + ' done.' + getFailedText(),
            'Confirm the name of the file first, then save the next one.',
            [ 'Save file ' + (index + 1) + ' of ' + ids.length, function () {
                saveNext(index);
            } ],
            [ 'All as one ZIP file instead', saveZip ]
        );
    }

    /** The browser asks for a name. */
    function showChoice(first) {
        show(
            'Your browser asks for the name of every file.',
            'One ZIP file needs only one answer. To save all files with one tap, turn off "Ask where to save files" in Chrome under Settings > Downloads.',
            [ 'Save all ' + ids.length + ' as one ZIP file', saveZip ],
            [ 'Save one by one', function () {
                showNext(first);
            } ]
        );
        const off = document.createElement('button');
        off.type = 'button';
        off.className = 'link';
        off.textContent = 'I turned it off, save all';
        off.onclick = function () {
            off.remove();
            saveAll(first);
        };
        hint.append(document.createElement('br'), off);
    }

    async function tryFirst() {
        let index = 0;
        let isSaved = false;
        while (!isSaved && index < ids.length) {
            show('Saving file ' + (index + 1) + ' of ' + ids.length + '.');
            isSaved = await saveFile(index++);
        }

        if (index >= ids.length) {
            showNext(index);
            return;
        }

        show(
            'Did your browser ask for a file name?',
            'This is only asked once, so that no file gets lost.',
            [ 'No, save the rest', function () {
                saveAll(index);
            } ],
            [ 'Yes, it asked', function () {
                setAsks('yes');
                showChoice(index);
            } ]
        );
    }

    if (params.get('type') === 'zip') {
        saveZip();
    } else if (ids.length === 1) {
        startFile(0);
        show('Your file is being saved in Downloads. Then you can go back.');
    } else if (getAsks() === 'no') {
        saveAll(0);
    } else if (getAsks() === 'yes') {
        showChoice(0);
    } else {
        tryFirst();
    }
}());
