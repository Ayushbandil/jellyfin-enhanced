import { describe, expect, it, vi } from 'vitest';

vi.mock('lib/globalize', () => ({ default: {
    translate: (key: string, ...args: unknown[]) => [ key, ...args ].join(' '),
    getCurrentDateTimeLocale: () => 'en-US'
} }));
vi.mock('scripts/datetime', () => ({ default: {
    toLocaleDateString: (date: Date, options: Intl.DateTimeFormatOptions) => date.toLocaleDateString('en-US', options)
} }));

import { formatDay, getHideText, getReason, getTitles, parseDay } from './memoryText';

describe('memoryText', () => {
    it('keeps the day in every time zone', () => {
        expect(formatDay(parseDay('2026-12-30'))).toBe('2026-12-30');
        expect(formatDay(parseDay('2026-01-01'))).toBe('2026-01-01');
    });

    it('counts the years', () => {
        const today = new Date(2026, 11, 30);
        expect(getReason({ Kind: 'OnThisDay', Start: '2025-12-30' }, today)).toBe('MemoryYearAgoToday');
        expect(getReason({ Kind: 'OnThisDay', Start: '2020-12-30' }, today)).toBe('MemoryYearsAgoToday 6');
        expect(getReason({ Kind: 'ThisMonth', Start: '2024-12-01' }, today)).toBe('MemoryYearsAgoMonth 2');
    });

    it('uses the date if there is no title, and only the known part of it', () => {
        expect(getTitles({ Kind: 'ThisMonth', Title: null, Start: '2013-10-01', HasDay: true, Years: [ 2013 ] })).toEqual({ title: 'October 1, 2013' });
        expect(getTitles({ Kind: 'Surprise', Title: 'Stonefield', Start: '2024-07-01', HasDay: false, Years: [ 2024 ] })).toEqual({ title: 'Stonefield', date: 'July 2024' });
        expect(getTitles({ Kind: 'Tradition', Title: 'Diwali', Start: '2024-10-01', HasDay: true, Years: [ 2024, 2025 ] }).date).toBe('2024 · 2025');
        expect(getTitles({ Kind: 'ThenAndNow', Title: 'Lakeville', Start: '2024-02-10', HasDay: true, Years: [ 2024 ] }).date).toBe('2024');
    });

    it('names what gets hidden', () => {
        expect(getHideText({ Type: 'Date', Key: '2024-12-30' })).toBe('MemoryHideDate December 30, 2024');
        expect(getHideText({ Type: 'Event', Key: 'x', Name: 'Aurora' })).toBe('MemoryHide Aurora');
    });
});
