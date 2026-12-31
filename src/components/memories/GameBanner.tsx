import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import { type Memory, usePicture } from './useMemories';
import { useMemoryGame } from './useMemoryGame';

import './memories.scss';

const Cover: FC<{ memory: Memory }> = ({ memory }) => {
    const { url } = usePicture(`/Memories/Cover/${memory.CoverId}?tag=${memory.CoverTag ?? ''}`);
    return url ? <img className='memoryImage' src={url} alt='' /> : null;
};

interface GameBannerProps {
    /** Its cover is the picture. A photo of the game would give something away. */
    memory?: Memory
}

/** Leads to the guessing game, if there are enough photos for one. */
const GameBanner: FC<GameBannerProps> = ({ memory }) => {
    const { data: game } = useMemoryGame();
    if (!game?.Questions.length) return null;

    const answered = game.Questions.filter(question => question.Answer).length;

    let text = globalize.translate('MemoryGameHelp', game.Questions.length);
    if (answered === game.Questions.length) text = globalize.translate('MemoryGameMore');
    else if (answered) text = globalize.translate('MemoryGameContinue', answered + 1, game.Questions.length);

    return (
        <div className='memoryGameBanner'>
            <a href='#/memories/game'>
                {memory && <Cover memory={memory} />}
                <span className='memoryText'>
                    <span>
                        <span className='memoryTitle'>{globalize.translate('MemoryGame')}</span>
                        <span className='memoryDate'>{text}</span>
                    </span>
                    <span className='memoryGamePlay material-icons play_arrow' aria-hidden='true' />
                </span>
            </a>
        </div>
    );
};

export default GameBanner;
