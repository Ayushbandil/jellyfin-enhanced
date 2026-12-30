import globalize from 'lib/globalize';
import datetime from 'scripts/datetime';

import { getDayText } from './memoryText';
import type { Option, Question, Story } from './useMemoryGame';

const MONTH_LENGTH = '2026-12'.length;
const CHEERS = 3;

export function getOptionText({ Title, Visit, Date: date, Hour, Door }: Option) {
    if (Visit) return globalize.translate('MemoryGameVisitNumber', Visit);
    if (date) return date.length === MONTH_LENGTH ? getDayText(`${date}-01`, false) : getDayText(date);
    if (typeof Hour === 'number') return globalize.translate('MemoryGameTimeOption', datetime.getDisplayTime(new Date(2026, 0, 1, Hour)));
    if (Door) return globalize.translate(`MemoryGameDoor${Door}`);
    return Title || '';
}

/** The title and date of a photo. */
export function getStoryText({ Title, Start, HasDay }: Story) {
    if (!Start) return globalize.translate('MemoryNoAccess');
    return [ Title, getDayText(Start, HasDay) ].filter(Boolean).join(', ');
}

/** A few warm words and the points. */
export function getCheer({ Answer, IsAgain }: Pick<Question, 'Answer' | 'IsAgain'>, number: number) {
    if (!Answer) return '';
    const variant = number % CHEERS + 1;
    let words = `MemoryGameWrong${variant}`;
    if (Answer.Option === Answer.CorrectOption) words = IsAgain ? 'MemoryGameAgainRight' : `MemoryGameRight${variant}`;
    else if (Answer.Points) words = 'MemoryGameClose';
    return globalize.translate(words) + (Answer.Points ? ` ${globalize.translate('MemoryGamePoints', Answer.Points.toLocaleString())}` : '');
}
