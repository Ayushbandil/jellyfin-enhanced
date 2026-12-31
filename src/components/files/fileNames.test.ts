import { describe, expect, it } from 'vitest';

import { formatEventName, isEventName, parseEventName, splitExtension } from './fileNames';

describe('event folder names', () => {
    it('splits and joins', () => {
        for (const name of [ '2024-05 Yosemite', '2024-05-12 Mount Cedar Visit#2', '2024-05 Cedar Arm 2nd Visit' ]) {
            const event = parseEventName(name)!;
            const number = /\d+/.exec(event.visit)?.[0] ?? '';
            expect(formatEventName(event.date, event.title, number, event.visit)).toBe(name);
        }
        expect(parseEventName('2024-05 Cedar Arm 2nd Visit')).toEqual({ date: '2024-05', title: 'Cedar Arm', visit: '2nd Visit' });
        expect(parseEventName('Drone')).toBeNull();
    });

    it('writes a new visit number', () => {
        expect(formatEventName('2024-05', 'Yosemite', '3', '2nd Visit')).toBe('2024-05 Yosemite Visit#3');
        expect(formatEventName('2024-05', 'Yosemite', '', 'Visit#2')).toBe('2024-05 Yosemite');
    });

    it('knows which names Memories finds', () => {
        expect(isEventName('2024-05 Yosemite')).toBe(true);
        expect(isEventName('2024-13 Yosemite')).toBe(false);
        expect(isEventName('Yosemite')).toBe(false);
    });

    it('splits the extension', () => {
        expect(splitExtension('a.b.jpg')).toEqual([ 'a.b', '.jpg' ]);
        expect(splitExtension('folder')).toEqual([ 'folder', '' ]);
    });
});
