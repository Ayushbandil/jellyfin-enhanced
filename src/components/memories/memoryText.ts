import globalize from 'lib/globalize';
import datetime from 'scripts/datetime';

import type { HiddenMemory, Memory } from './useMemories';

/** Reads a date like 2026-12-30 as a day here, not as midnight in London. */
export const parseDay = (date: string) => {
    const [ year, month, day ] = date.split('-').map(Number);
    return new Date(year, month - 1, day);
};

/** Writes a date like 2026-12-30. */
export const formatDay = (date: Date) => [
    date.getFullYear(),
    String(date.getMonth() + 1).padStart(2, '0'),
    String(date.getDate()).padStart(2, '0')
].join('-');

export const getDayText = (date: string, hasDay = true) => datetime.toLocaleDateString(
    parseDay(date),
    { year: 'numeric', month: 'long', ...(hasDay && { day: 'numeric' }) }
);

/** Says why a memory shows up. */
export function getReason({ Kind, Start }: Pick<Memory, 'Kind' | 'Start'>, today: Date) {
    const years = today.getFullYear() - parseDay(Start).getFullYear();
    switch (Kind) {
        case 'OnThisDay':
            return years === 1 ? globalize.translate('MemoryYearAgoToday') : globalize.translate('MemoryYearsAgoToday', years);
        case 'ThisMonth':
            return years === 1 ? globalize.translate('MemoryYearAgoMonth') : globalize.translate('MemoryYearsAgoMonth', years);
        case 'ThenAndNow':
            return globalize.translate('MemoryThenAndNow');
        case 'Tradition':
            return globalize.translate('MemoryTradition');
        default:
            return globalize.translate('MemorySurprise');
    }
}

/** Gets the title, and the date below it unless the title already is the date. */
export function getTitles({ Kind, Title, Start, HasDay, Years }: Pick<Memory, 'Kind' | 'Title' | 'Start' | 'HasDay' | 'Years'>) {
    // Both visits to a place can be in the same year
    const date = Years.length > 1 || Kind === 'ThenAndNow' ? Years.join(' · ') : getDayText(Start, HasDay);
    return Title ? { title: Title, date } : { title: date };
}

/** Says what hiding would hide. */
export function getHideText({ Type, Key, Name }: HiddenMemory) {
    return Type === 'Date' ?
        globalize.translate('MemoryHideDate', getDayText(Key)) :
        globalize.translate('MemoryHide', Name || Key);
}
