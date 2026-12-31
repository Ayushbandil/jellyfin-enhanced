import classNames from 'classnames';
import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import { useMemoryScores } from './useMemoryGame';

const MAX_ROWS = 5;

/** The points of the family, the most first. The user is always in the list. */
const GameScores: FC<{ className?: string }> = ({ className }) => {
    const { data } = useMemoryScores();
    if (!data?.some(score => score.Points)) return null;

    const ranked = data.map(score => ({ ...score, rank: data.filter(other => other.Points > score.Points).length + 1 }));
    const top = ranked.slice(0, MAX_ROWS);
    const me = ranked.find(score => score.IsMe);
    const shown = me && !top.includes(me) ? [ ...top.slice(0, -1), me ] : top;

    return (
        <section className={classNames('memoryGameScores', className)}>
            <h2>{globalize.translate('MemoryGameScores')}</h2>
            <ol>
                {shown.map(({ rank, Name, Points, IsMe }) => (
                    <li key={Name} className={classNames({ me: IsMe })}>
                        <span>{rank}</span>
                        <span>{Name}</span>
                        <span>{globalize.translate('MemoryGamePoints', Points.toLocaleString())}</span>
                    </li>
                ))}
            </ol>
        </section>
    );
};

export default GameScores;
