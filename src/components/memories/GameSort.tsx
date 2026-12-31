import classNames from 'classnames';
import React, { type FC, useCallback, useEffect, useRef, useState } from 'react';

import GamePhoto from './GamePhoto';
import { getStoryText, getVisitText } from './gameText';
import type { Question } from './useMemoryGame';

/** So many pixels are still a tap. */
const TAP_DISTANCE = 8;

interface GameSortProps {
    question: Question
    number: number
    /** The number of the photo for each visit. */
    order: number[]
    isDisabled: boolean
    onChange: (order: number[]) => void
    onLoad: (image?: HTMLImageElement) => void
}

const swap = (order: number[], a: number, b: number) => order.map(photo => {
    if (photo === a) return b;
    return photo === b ? a : photo;
});

/** Photos that change places, by dragging one onto another or by tapping both. */
const GameSort: FC<GameSortProps> = ({ question, number, order, isDisabled, onChange, onLoad }) => {
    const { Key, Answer } = question;
    const visits = question.Visits!;
    const listRef = useRef<HTMLDivElement>(null);
    const start = useRef<{ x: number, y: number, isMoving: boolean }>();
    const [ selected, setSelected ] = useState<number>();
    const [ target, setTarget ] = useState<number>();

    useEffect(() => {
        // Without this, Chrome takes a quick drag for a swipe and drops a tap right after it
        const list = listRef.current;
        const onTouch = (event: TouchEvent) => event.preventDefault();
        list?.addEventListener('touchmove', onTouch, { passive: false });
        return () => list?.removeEventListener('touchmove', onTouch);
    }, []);

    /** Finds the other photo at a point. */
    const findPhoto = (x: number, y: number, dragged: number) => {
        const button = Array.from(listRef.current?.querySelectorAll('button') ?? []).find(({ value, offsetLeft, offsetTop, offsetWidth, offsetHeight }) => {
            // The place of the photo itself, wherever it was dragged to
            const list = listRef.current!.getBoundingClientRect();
            const [ left, top ] = [ x - list.left - offsetLeft, y - list.top - offsetTop ];
            return Number(value) !== dragged && left >= 0 && top >= 0 && left < offsetWidth && top < offsetHeight;
        });
        return button ? Number(button.value) : undefined;
    };

    const onDown = useCallback((event: React.PointerEvent<HTMLButtonElement>) => {
        if (!event.isPrimary || event.button) return;
        start.current = { x: event.clientX, y: event.clientY, isMoving: false };
        event.currentTarget.setPointerCapture(event.pointerId);
    }, []);
    const onMove = useCallback((event: React.PointerEvent<HTMLButtonElement>) => {
        if (!start.current || !event.isPrimary || !event.buttons) return;
        const [ x, y ] = [ event.clientX - start.current.x, event.clientY - start.current.y ];
        if (!start.current.isMoving && Math.hypot(x, y) < TAP_DISTANCE) return;
        start.current.isMoving = true;
        event.currentTarget.style.transform = `translate(${x}px, ${y}px) scale(0.92)`;
        event.currentTarget.classList.add('dragged');
        setSelected(undefined);
        setTarget(findPhoto(event.clientX, event.clientY, Number(event.currentTarget.value)));
    }, []);
    const onEnd = useCallback((event: React.PointerEvent<HTMLButtonElement>) => {
        event.currentTarget.style.transform = '';
        event.currentTarget.classList.remove('dragged');
        setTarget(undefined);
        const photo = Number(event.currentTarget.value);
        const other = start.current?.isMoving && event.type === 'pointerup' ? findPhoto(event.clientX, event.clientY, photo) : undefined;
        if (other !== undefined) onChange(swap(order, photo, other));
    }, [ onChange, order ]);
    const onClick = useCallback((event: React.MouseEvent<HTMLButtonElement>) => {
        // The end of dragging is a click too
        const wasMoving = start.current?.isMoving;
        start.current = undefined;
        if (wasMoving) return;
        const photo = Number(event.currentTarget.value);
        if (selected !== undefined && selected !== photo) onChange(swap(order, selected, photo));
        setSelected(selected === undefined ? photo : undefined);
    }, [ onChange, order, selected ]);

    return (
        <div ref={listRef} className={classNames('memoryGamePictures memoryGameSort', { rows: visits.length === 3 })}>
            {[ ...order ].sort((a, b) => a - b).map(photo => {
                const slot = order.indexOf(photo);
                const isRight = Answer?.CorrectOrder?.[slot] === photo;
                const visit = getVisitText(visits[Answer?.CorrectOrder?.indexOf(photo) ?? slot]);
                return (
                    <button
                        key={photo}
                        type='button'
                        value={photo}
                        disabled={isDisabled}
                        aria-label={[ visit, Answer && getStoryText(Answer.Stories[photo]) ].filter(Boolean).join(': ')}
                        aria-pressed={selected === photo}
                        className={classNames('memoryGameOption memoryGamePicture', `slot${slot}`, { selected: selected === photo, target: target === photo, right: Answer && isRight, wrong: Answer && !isRight })}
                        onPointerDown={onDown}
                        onPointerMove={onMove}
                        onPointerUp={onEnd}
                        onPointerCancel={onEnd}
                        onClick={onClick}
                    >
                        <GamePhoto question={Key} number={number} photo={photo} onDone={onLoad} />
                        {Answer && <span className='memoryGameCaption'>{getStoryText(Answer.Stories[photo])}</span>}
                        {Answer && <span className={`memoryGameMark material-icons ${isRight ? 'check' : 'close'}`} aria-hidden='true' />}
                    </button>
                );
            })}
            {visits.map((_, slot) => {
                // With the answer, every photo has the name of its own visit
                const visit = getVisitText(visits[Answer?.CorrectOrder?.indexOf(order[slot]) ?? slot]);
                return <span key={visit} className={`memoryGameSlot slot${slot}`} aria-hidden='true'>{visit}</span>;
            })}
        </div>
    );
};

export default GameSort;
