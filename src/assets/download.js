/* The Android app opens this page in the browser, because the app can't download several files. */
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

    const isZip = params.get('type') === 'zip';
    const text = document.getElementById('text');
    const start = document.getElementById('start');
    const query = '?ApiKey=' + encodeURIComponent(token);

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
        text.textContent = 'The ZIP file is being downloaded. You can go back to the app.';
    }

    function downloadNext(index) {
        if (index >= ids.length) {
            text.textContent = 'All downloads were started. You can go back to the app.';
            return;
        }

        text.textContent = 'Starting download ' + (index + 1) + ' of ' + ids.length + '. If the browser asks, allow several downloads.';
        const link = document.createElement('a');
        link.href = '../../Items/' + ids[index] + '/Download' + query;
        link.download = '';
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(downloadNext, 500, index + 1);
    }

    text.textContent = isZip ? 'Your files will be saved as one ZIP file in Downloads.' :
        'Your files will be saved in Downloads: ' + ids.length;
    start.hidden = false;
    start.addEventListener('click', function () {
        start.disabled = true;
        if (isZip) downloadZip();
        else downloadNext(0);
    });
}());
