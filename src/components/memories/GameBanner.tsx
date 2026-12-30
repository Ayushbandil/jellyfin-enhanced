import Button from '@mui/material/Button';
import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import { useMemoryGame } from './useMemoryGame';

import './memories.scss';

/** Leads to the guessing game, if there are enough photos for one. */
const GameBanner: FC = () => {
    const { data: game } = useMemoryGame();
    if (!game?.Questions.length) return null;

    const answered = game.Questions.filter(question => question.Answer).length;
    let label = 'MemoryGamePlay';
    if (answered) label = answered < game.Questions.length ? 'MemoryGameContinue' : 'MemoryGameResult';

    return (
        <div className='memoryGameBanner'>
            <div>
                <h2>{globalize.translate('MemoryGame')}</h2>
                <p>
                    {globalize.translate('MemoryGameHelp')}
                    {game.Streak > 1 && <> {globalize.translate('MemoryGameStreak', game.Streak)}.</>}
                </p>
            </div>
            <Button variant='contained' href='#/memories/game'>{globalize.translate(label)}</Button>
        </div>
    );
};

export default GameBanner;
