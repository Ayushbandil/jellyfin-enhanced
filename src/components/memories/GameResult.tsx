import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import GameScores from './GameScores';
import GameScreen from './GameScreen';
import GameSmile from './GameSmile';
import type { Game } from './useMemoryGame';

const MAX_POINTS = 10;

interface GameResultProps {
    game: Game
    isPending: boolean
    onNext: () => void
}

const GameResult: FC<GameResultProps> = ({ game, isPending, onNext }) => {
    const total = game.Questions.reduce((sum, { Answer }) => sum + (Answer?.Points || 0), 0);

    const isAllRight = game.Questions.every(({ Answer }) => Answer?.Option === Answer?.CorrectOption);

    return (
        <GameScreen className='memoryGameResult'>
            <GameSmile game={game} />
            <div className='memoryGamePanel'>
                <h1>{total.toLocaleString()}</h1>
                <p>
                    <span>{globalize.translate('MemoryGameTotal', (game.Questions.length * MAX_POINTS).toLocaleString())}</span>
                    {isAllRight && <b>{globalize.translate('MemoryGameAllRight')}</b>}
                    {game.Streak > 1 && <b>{globalize.translate('MemoryGameStreak', game.Streak)}</b>}
                </p>
                <GameScores />
                <button type='button' className='memoryGameButton main' disabled={isPending} aria-busy={isPending} onClick={onNext}>
                    {globalize.translate('MemoryGameMore')}
                    {isPending && <span className='memoryGameSpinner' aria-hidden='true' />}
                </button>
            </div>
        </GameScreen>
    );
};

export default GameResult;
