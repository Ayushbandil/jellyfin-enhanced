/**
 * Covers the page from the tap until the gallery is there.
 * @module components/slideshow/galleryCurtain
 */
import './style.scss';

/** The curtain never stays longer, whatever happens to the gallery. */
const MAX_TIME = 15 * 1000;

let curtain;
let timeout;

/** Finds the picture that a card already shows, also after a tap on its name. */
function getCardImage(element) {
    const card = element.closest('.card, .listItem') ?? element;
    const image = card.querySelector('.memoryImage, .cardImageContainer img, .cardScalable img, .listItemImage img');
    if (image?.src) return image.src;

    for (const container of card.querySelectorAll('.cardImageContainer, .listItemImage')) {
        const url = /url\("?(.+?)"?\)/.exec(container.style.backgroundImage)?.[1];
        if (url) return url;
    }
}

/**
 * Shows the picture of a card on the whole screen.
 * @param {HTMLElement} card The card that was tapped.
 */
export function showCurtain(card) {
    hideCurtain();
    curtain = document.createElement('div');
    curtain.className = 'galleryCurtain';

    const url = getCardImage(card);
    if (url) {
        const image = document.createElement('img');
        image.src = url;
        image.alt = '';
        curtain.appendChild(image);
    }

    const ring = document.createElement('div');
    ring.className = 'galleryRing';
    curtain.appendChild(ring);
    document.body.appendChild(curtain);
    timeout = setTimeout(hideCurtain, MAX_TIME);
}

export function hideCurtain() {
    clearTimeout(timeout);
    curtain?.remove();
    curtain = null;
}
