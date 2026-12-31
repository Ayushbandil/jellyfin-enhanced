import globalize from 'lib/globalize';
import datetime from 'scripts/datetime';

import { getDayText } from './memoryText';
import type { Option, Question, Story } from './useMemoryGame';

/** A shorter date is a year. */
const MONTH_LENGTH = '2026-12'.length;
/** Longer lines don't fit on a small phone. */
const MAX_LINE = 44;
/** With a long title, the shortest wording is enough. */
const MAX_QUESTION = 60;

export function getOptionText({ Title, Visit, Date: date, Hour, Day }: Option) {
    if (Visit) return globalize.translate('MemoryGameVisitNumber', Visit);
    if (date && date.length < MONTH_LENGTH) return date;
    if (date) return date.length === MONTH_LENGTH ? getDayText(`${date}-01`, false) : getDayText(date);
    if (typeof Hour === 'number') return globalize.translate('MemoryGameTimeOption', datetime.getDisplayTime(new Date(2026, 0, 1, Hour)));
    if (Day) return globalize.translate('MemoryGameTripDayOption', Day);
    return Title || '';
}

/** The title and date of a photo. */
export function getStoryText({ Title, Start, HasDay }: Story) {
    if (!Start) return globalize.translate('MemoryNoAccess');
    return [ Title, getDayText(Start, HasDay) ].filter(Boolean).join(', ');
}

/** The texts to choose from, or nothing if the photos are the options. */
export function getOptionTexts({ Kind, Options }: Pick<Question, 'Kind' | 'Options'>) {
    if (Kind !== 'Between' || !Options) return Options?.map(getOptionText);
    return [
        globalize.translate('MemoryGameBefore', getOptionText(Options[0])),
        globalize.translate('MemoryGameInBetween'),
        globalize.translate('MemoryGameAfter', getOptionText(Options[2]))
    ];
}

const VISITS = [ '', 'MemoryGameFirstTime', 'MemoryGameSecondTime', 'MemoryGameThirdTime', 'MemoryGameFourthTime', 'MemoryGameFifthTime' ];

/** The name of a visit that a photo belongs to, with its place if there are several. */
export function getVisitText({ Title, Visit }: Option) {
    const text = VISITS[Visit!] ? globalize.translate(VISITS[Visit!]) : globalize.translate('MemoryGameVisitNumber', Visit!);
    return [ Title, text ].filter(Boolean).join(', ');
}

export function getQuestionText({ Kind, Subject, Wording }: Pick<Question, 'Kind' | 'Subject' | 'Wording'>) {
    const name = Kind === 'Visits' && !Subject ? 'VisitsMatch' : Kind;
    const text = globalize.translate(`MemoryGame${name}${Wording}`, Subject || '');
    return text.length > MAX_QUESTION ? globalize.translate(`MemoryGame${name}1`, Subject || '') : text;
}

/** How far off a date was. */
function getDistance(chosen: string, right: string) {
    if (right.length === MONTH_LENGTH) {
        const [ month, rightMonth ] = [ chosen, right ].map(date => Number(date.slice(0, 4)) * 12 + Number(date.slice(5)));
        return { unit: 'Month', count: Math.abs(month - rightMonth) };
    }
    return { unit: 'Day', count: Math.round(Math.abs(Date.parse(chosen) - Date.parse(right)) / 86400000) };
}

/** Says what was off about a wrong date. */
function getDateMistake(chosen: string, right: string, isClose: boolean) {
    const { unit, count } = getDistance(chosen, right);
    if (isClose) return globalize.translate(`MemoryGameClose${unit}${count === 1 ? '' : 's'}`, count);
    if (unit === 'Day') return '';
    if (count % 12 === 0) return globalize.translate('MemoryGameRightMonth');
    return chosen.slice(0, 4) === right.slice(0, 4) ? globalize.translate('MemoryGameRightYear') : '';
}

/** Says when the chosen event really was. */
function getTitleMistake(title: string, month: string) {
    const text = globalize.translate('MemoryGameWas', title, getDayText(`${month}-01`, false));
    return text.length <= MAX_LINE ? text : '';
}

/** Any of three, so that one question doesn't always get the same words. */
const getNumber = (key: string) => parseInt(key.slice(-6), 16) % 3 + 1;

function getMistake({ Key, Kind, Options, Answer }: Question) {
    const { Option: option, CorrectOption, Points, Chosen, Order, CorrectOrder } = Answer!;
    const placed = Order?.filter((photo, i) => photo === CorrectOrder?.[i]).length;
    if (placed) return globalize.translate('MemoryGameSortSome', placed, Order!.length);
    const chosen = Options?.[option];
    const right = Options?.[CorrectOption];
    let text = '';
    if (Kind !== 'Year' && chosen?.Date && right?.Date) text = getDateMistake(chosen.Date, right.Date, Points > 0);
    else if (chosen?.Title && Chosen) text = getTitleMistake(chosen.Title, Chosen);
    return text || globalize.translate(`MemoryGameWrong${getNumber(Key)}`);
}

function getPraise({ Key, IsAgain, Answer }: Question) {
    const { YearsAgo, Visit, VisitCount } = Answer!;
    if (IsAgain) return globalize.translate('MemoryGameAgainRight');
    if (YearsAgo) return globalize.translate(YearsAgo === 1 ? 'MemoryGameYearAgo' : 'MemoryGameYearsAgo', YearsAgo);
    if (Visit && VisitCount) return globalize.translate('MemoryGameVisitOf', Visit, VisitCount);
    return globalize.translate(`MemoryGameRight${getNumber(Key)}`);
}

/** A few warm words that say how close it was or something about the photo, and the points. */
export function getCheer(question: Question) {
    const { Answer } = question;
    if (!Answer) return '';
    const words = Answer.Option === Answer.CorrectOption ? getPraise(question) : getMistake(question);
    return words + (Answer.Points ? ` ${globalize.translate('MemoryGamePoints', Answer.Points.toLocaleString())}` : '');
}
