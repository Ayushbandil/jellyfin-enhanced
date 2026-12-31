import { describe, expect, it, vi } from 'vitest';

import { getCheer, getOptionTexts, getQuestionText, getVisitText } from './gameText';
import type { Question } from './useMemoryGame';

vi.mock('lib/globalize', () => ({
    default: { translate: (key: string, ...values: unknown[]) => [ key, ...values ].join(' ').trim() }
}));
vi.mock('scripts/datetime', () => ({
    default: {
        toLocaleDateString: (date: Date) => `${date.getFullYear()}/${date.getMonth() + 1}`,
        getDisplayTime: (date: Date) => `${date.getHours()}:00`
    }
}));

const ask = (question: Partial<Question>, answer?: Partial<NonNullable<Question['Answer']>>): Question => ({
    Key: '0000000000000001',
    Kind: 'When',
    PhotoCount: 1,
    Lead: 0,
    Wording: 2,
    Help: [],
    IsFinale: false,
    IsAgain: false,
    ...question,
    Answer: answer && { Points: 0, Option: 0, CorrectOption: 1, Stories: [], ...answer }
});

describe('memories game texts', () => {
    it('writes every kind of option', () => {
        expect(getOptionTexts(ask({ Kind: 'Year', Options: [ { Date: '2023' }, { Date: '2024' } ] }))).toEqual([ '2023', '2024' ]);
        expect(getOptionTexts(ask({ Options: [ { Date: '2024-03' } ] }))).toEqual([ '2024/3' ]);
        expect(getOptionTexts(ask({ Kind: 'TripDay', Options: [ { Day: 2 } ] }))).toEqual([ 'MemoryGameTripDayOption 2' ]);
        expect(getOptionTexts(ask({ Kind: 'Between', Options: [ { Title: 'A' }, {}, { Title: 'B' } ] })))
            .toEqual([ 'MemoryGameBefore A', 'MemoryGameInBetween', 'MemoryGameAfter B' ]);
        expect(getOptionTexts(ask({ Kind: 'Find' }))).toBeUndefined();
    });

    it('takes the shortest wording with a long title', () => {
        expect(getQuestionText(ask({ Kind: 'Find', Subject: 'Prague' }))).toBe('MemoryGameFind2 Prague');
        expect(getQuestionText(ask({ Kind: 'Find', Subject: 'x'.repeat(60) }))).toMatch(/^MemoryGameFind1 /);
    });

    it('says how far off a date was', () => {
        const dates = (chosen: string, right: string, Points = 0) => getCheer(ask({ Options: [ { Date: chosen }, { Date: right } ] }, { Points }));
        expect(dates('2024-12', '2025-01', 3)).toBe('MemoryGameCloseMonth 1 MemoryGamePoints 3');
        expect(dates('2025-04', '2025-01', 3)).toBe('MemoryGameCloseMonths 3 MemoryGamePoints 3');
        expect(dates('2024-01', '2025-01')).toBe('MemoryGameRightMonth');
        expect(dates('2025-12', '2025-01')).toBe('MemoryGameRightYear');
        expect(dates('2023-11', '2025-01')).toBe('MemoryGameWrong2');
        expect(dates('2025-01-08', '2024-12-25', 3)).toBe('MemoryGameCloseDays 14 MemoryGamePoints 3');
        expect(dates('2024-06-05', '2024-12-25')).toBe('MemoryGameWrong2');
    });

    it('says when the chosen event was, or something about the right one', () => {
        const Options = [ { Title: 'Rome' }, { Title: 'Prague' } ];
        expect(getCheer(ask({ Kind: 'Trip', Options }, { Chosen: '2019-05' }))).toBe('MemoryGameWas Rome 2019/5');
        expect(getCheer(ask({ Kind: 'Trip', Options }, { Option: 1, Points: 10, YearsAgo: 3 }))).toBe('MemoryGameYearsAgo 3 MemoryGamePoints 10');
        expect(getCheer(ask({ Kind: 'Trip', Options }, { Option: 1, Points: 10, Visit: 2, VisitCount: 4 }))).toBe('MemoryGameVisitOf 2 4 MemoryGamePoints 10');
        expect(getCheer(ask({ Kind: 'Trip', Options, IsAgain: true }, { Option: 1, Points: 10, YearsAgo: 3 }))).toBe('MemoryGameAgainRight MemoryGamePoints 10');
    });

    it('names the visits, and says how many are in the right place', () => {
        expect([ 1, 5, 6 ].map(Visit => getVisitText({ Visit }))).toEqual([ 'MemoryGameFirstTime', 'MemoryGameFifthTime', 'MemoryGameVisitNumber 6' ]);
        expect(getVisitText({ Title: 'Rome', Visit: 2 })).toBe('Rome, MemoryGameSecondTime');
        expect(getQuestionText(ask({ Kind: 'Visits', Subject: 'Rome' }))).toBe('MemoryGameVisits2 Rome');
        expect(getQuestionText(ask({ Kind: 'Visits' }))).toMatch(/^MemoryGameVisitsMatch2/);
        expect(getCheer(ask({ Kind: 'Visits' }, { Option: -1, Points: 4, Order: [ 0, 1, 3, 2 ], CorrectOrder: [ 0, 1, 2, 3 ] })))
            .toBe('MemoryGameSortSome 2 4 MemoryGamePoints 4');
    });
});
