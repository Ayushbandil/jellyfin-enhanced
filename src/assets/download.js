/* The Android app opens this page in the browser, because the app can't save files where the gallery finds them. */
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
    if (!token || !ids.length) return;

    const text = document.getElementById('text');
    const again = document.getElementById('start');
    const zip = document.getElementById('zip');
    const query = '?ApiKey=' + encodeURIComponent(token);
    let isZip = params.get('type') === 'zip';
    let run = 0;

    // Browsers can hold back downloads that start without a tap
    function showDone(message) {
        const hint = isZip || ids.length === 1 ? '' : ' If the browser asks to download multiple files, choose Allow. It asks only once.';
        text.textContent = message + hint + ' Then you can go back to the app.';
        again.hidden = false;
    }

    function downloadZip() {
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
        showDone('The ZIP file is being saved in Downloads.');
    }

    function downloadNext(index, current) {
        if (current !== run) return;
        if (index >= ids.length) {
            showDone(ids.length === 1 ? 'Your file is being saved in Downloads.' : 'Your ' + ids.length + ' files are being saved in Downloads.');
            return;
        }

        text.textContent = 'Starting download ' + (index + 1) + ' of ' + ids.length + '.' + (ids.length > 100 ? ' Keep this page open.' : '');
        const link = document.createElement('a');
        link.href = '../../Items/' + ids[index] + '/Download' + query;
        link.download = '';
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(downloadNext, 500, index + 1, current);
    }

    function download() {
        run++;
        again.hidden = true;
        zip.hidden = isZip || ids.length === 1;
        if (isZip) downloadZip();
        else downloadNext(0, run);
    }

    again.addEventListener('click', download);
    zip.addEventListener('click', function () {
        isZip = true;
        download();
    });
    download();
}());
