/** The parts of the name of an event folder, such as "2024-05 Yosemite Visit#2". */
export interface EventName {
    date: string
    title: string
    /** The visit as it is written in the name, such as "Visit#2" or "2nd Visit". */
    visit: string
}

const EVENT_DATE = /^\d{4}-\d{2}(?:-\d{2})?(?=\s)/;
const EVENT_VISIT = /\s(?:visit ?#? ?\d+|\d+[a-z]{2} visit)$/i;

/** Splits the name of an event folder, or returns null for other names. */
export function parseEventName(name: string): EventName | null {
    const text = name.trim();
    const date = EVENT_DATE.exec(text)?.[0];
    if (!date) return null;

    const rest = text.slice(date.length);
    const visit = EVENT_VISIT.exec(rest)?.[0] ?? '';
    const title = rest.slice(0, rest.length - visit.length).trim();
    // A folder can be called "2024-05 Visit#2"
    return title ? { date, title, visit: visit.trim() } : { date, title: rest.trim(), visit: '' };
}

/** Gets the number of a visit. */
export const getVisitNumber = (visit: string) => /\d+/.exec(visit)?.[0] ?? '';

/** Puts the name of an event folder together. The visit stays as it was written as long as its number is the same. */
export function formatEventName(date: string, title: string, visitNumber: string, oldVisit = '') {
    const number = visitNumber.trim();
    const visit = getVisitNumber(oldVisit) === number ? oldVisit : `Visit#${number}`;
    return [ date.trim(), title.trim(), number && visit ].filter(Boolean).join(' ');
}

/** Whether a folder name starts with a date, which is how Memories finds events. */
export const isEventName = (name: string) => /^\d{4}-(0[1-9]|1[0-2])(-\d{2})?\s+\S/.test(name.trim());

/** Splits a file name into the name and the extension with its dot. */
export function splitExtension(name: string): [string, string] {
    const index = name.lastIndexOf('.');
    return index > 0 ? [ name.slice(0, index), name.slice(index) ] : [ name, '' ];
}
