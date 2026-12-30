import Button from '@mui/material/Button';
import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import GameSmile from './GameSmile';
import { getStoryText } from './gameText';
import type { Game } from './useMemoryGame';

const MAX_POINTS = 1000;

interface GameResultProps {
    game: Game
    isExtra: boolean
    isPending: boolean
    onExtra: () => void
}

const GameResult: FC<GameResultProps> = ({ game, isExtra, isPending, onExtra }) => {
    const total = game.Questions.reduce((sum, { Answer }) => sum + (Answer?.Points || 0), 0);

    return (
        <div className='memoryGame memoryGameResult'>
            <h2>{globalize.translate('MemoryGameTotal', total.toLocaleString(), (game.Questions.length * MAX_POINTS).toLocaleString())}</h2>
            {!isExtra && (
                <p>
                    {game.Streak > 1 && <>{globalize.translate('MemoryGameStreak', game.Streak)}. </>}
                    {globalize.translate('MemoryGameTomorrow')}
                </p>
            )}
            <GameSmile game={game} />
            <ol>
                {game.Questions.map(({ Options, Answer }, i) => (
                    // A round never changes its order
                    // eslint-disable-next-line react/no-array-index-key
                    <li key={i}>
                        <span>{Answer && getStoryText(Answer.Stories[Options ? 0 : Answer.CorrectOption])}</span>
                        <span>{globalize.translate('MemoryGamePoints', (Answer?.Points ?? 0).toLocaleString())}</span>
                    </li>
                ))}
            </ol>
            <Button variant='contained' size='large' disabled={isPending} onClick={onExtra}>{globalize.translate('MemoryGameExtra')}</Button>
            <Button href='#/memories'>{globalize.translate('Memories')}</Button>
        </div>
    );
};

export default GameResult;
