/*
 * The Android app opens this page in the browser for selections that do not fit in a URL. It downloads them as one ZIP file.
 * Older versions of the web client that are still open use it for every selection.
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
    const text = document.getElementById('text');
    if (!token || !ids.length) {
        text.textContent = 'This page has no list of files, for example because it was reloaded. '
            + 'Go back to Jellyfin, select the files again and choose Download.';
        return;
    }

    const form = document.createElement('form');
    form.method = 'post';
    form.action = '../../Items/Download/Zip?ApiKey=' + encodeURIComponent(token);
    const input = document.createElement('input');
    input.type = 'hidden';
    input.name = 'ids';
    input.value = ids.join(',');
    form.appendChild(input);
    document.body.appendChild(form);
    form.submit();
    form.remove();
    text.textContent = 'The ZIP file is being saved in Downloads. You can go back to Jellyfin.';
}());
