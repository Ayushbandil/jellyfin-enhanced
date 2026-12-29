/** Cards, and rows of item lists. Other lists, such as the play queue, handle clicks in their own way. */
export const SELECTABLE_SELECTOR = '.card, .itemsContainer .listItem[data-id]';

/**
 * Gets the card or list row that an element is part of.
 * @param {Element} [element] The element.
 * @returns {Element|null} The card or list row, or null if there is none.
 */
export function getSelectableElement(element) {
    return element?.closest?.(SELECTABLE_SELECTOR) ?? null;
}
