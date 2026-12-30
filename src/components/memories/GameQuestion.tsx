import Button from '@mui/material/Button';
import classNames from 'classnames';
import React, { type FC, useCallback, useEffect, useRef, useState } from 'react';

import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import GamePhoto from './GamePhoto';
import { getCheer, getOptionText, getStoryText } from './gameText';
import { openMemory } from './openMemory';
import { useHideMemory } from './useMemories';
import type { Game, Help } from './useMemoryGame';

/** How large the detail is at each stage of a zoomed photo. */
const ZOOM = [ 9, 6, 4, 2.5, 1.5 ];
const STAGE_SECONDS = 5;
const HELP_COST = 200;

/** A place in the photo that stays the same while it zooms out. */
const getFocus = (id: string, number: number) => {
    const seed = [ ...id ].reduce((sum, letter) => (sum * 31 + letter.charCodeAt(0)) % 9973, number * 577);
    return `${25 + seed % 51}% ${35 + seed % 41}%`;
};

interface GameQuestionProps {
    game: Game
    number: number
    isExtra: boolean
    isPending: boolean
    onGuess: (option: number, stage: number) => void
    onHelp: (help: Help) => void
    onNext: () => void
}

const GameQuestion: FC<GameQuestionProps> = ({ game, number, isExtra, isPending, onGuess, onHelp, onNext }) => {
    const { Kind, PhotoCount, Subject, Options, Dropped, Help: helps, IsAgain, Answer } = game.Questions[number];
    const { user } = useApi();
    const { mutate: hide, isSuccess: isHidden, isPending: isHiding } = useHideMemory();
    const photoRef = useRef<HTMLDivElement>(null);
    const [ isLoaded, setIsLoaded ] = useState(false);
    const [ stage, setStage ] = useState(0);

    const isZooming = Kind === 'Zoomed' && !Answer;
    useEffect(() => {
        if (!isZooming || !isLoaded || stage >= ZOOM.length - 1) return;
        const timer = setTimeout(() => setStage(stage + 1), STAGE_SECONDS * 1000);
        return () => clearTimeout(timer);
    }, [ isLoaded, isZooming, stage ]);

    const onLoad = useCallback(() => setIsLoaded(true), []);
    const onOption = useCallback((event: React.MouseEvent<HTMLButtonElement>) => {
        onGuess(Number(event.currentTarget.value), stage);
    }, [ onGuess, stage ]);
    const onDrop = useCallback(() => onHelp('Drop'), [ onHelp ]);
    const onPeek = useCallback(() => onHelp('Peek'), [ onHelp ]);

    const isDisabled = isPending || !!Answer || !(isLoaded || Kind === 'Door');
    // With several photos, the story is about the right one
    const story = Answer?.Stories[Options ? 0 : Answer.CorrectOption];
    const onOpen = useCallback(() => {
        openMemory({
            itemIds: story!.ItemIds,
            serverId: user?.ServerId,
            card: photoRef.current!,
            onHideItem: ({ Id }) => hide({ hidden: { Type: 'Item', Key: Id }, isHidden: true })
        });
    }, [ hide, story, user?.ServerId ]);
    const onLeaveOut = useCallback(() => {
        hide({ hidden: { Type: 'Item', Key: story!.ItemIds[0] }, isHidden: true });
    }, [ hide, story ]);

    const getOption = (option: number, content: React.ReactNode) => {
        const isRight = Answer?.CorrectOption === option;
        const isWrong = !!Answer && !isRight && Answer.Option === option;
        return (
            <button
                key={option}
                type='button'
                value={option}
                disabled={isDisabled || option === Dropped}
                className={classNames('memoryGameOption', { memoryGamePicture: !Options, right: isRight, wrong: isWrong, dropped: option === Dropped })}
                onClick={onOption}
            >
                {content}
                {isRight && <span className={classNames('material-icons check', { memoryGameMark: !Options })} aria-hidden='true' />}
                {isWrong && <span className={classNames('material-icons close', { memoryGameMark: !Options })} aria-hidden='true' />}
            </button>
        );
    };

    return (
        <div className='memoryGame'>
            <p className='memoryGameNumber'>{globalize.translate('MemoryGameNumber', number + 1, game.Questions.length)}</p>
            {IsAgain && !Answer && <p className='memoryGameAgain'>{globalize.translate('MemoryGameAgain')}</p>}

            {!Options && (
                <>
                    {!Answer && <h2>{globalize.translate(`MemoryGame${Kind}`, Subject || '')}</h2>}
                    <div className='memoryGamePictures' ref={photoRef}>
                        {Array.from({ length: PhotoCount }, (_, photo) => getOption(photo, (
                            <>
                                <GamePhoto gameId={game.Id} number={number} photo={photo} isExtra={isExtra} onDone={onLoad} />
                                {Answer && <span className='memoryText'>{getStoryText(Answer.Stories[photo])}</span>}
                            </>
                        )))}
                    </div>
                </>
            )}

            {Options && Kind !== 'Door' && (
                <div className='memoryGamePhotos' ref={photoRef}>
                    <div className={classNames('memoryGamePhoto', { memoryGamePrint: Answer })}>
                        <div className='memoryGameFrame'>
                            <GamePhoto
                                gameId={game.Id}
                                number={number}
                                isExtra={isExtra}
                                onDone={onLoad}
                                style={{ transform: isZooming ? `scale(${ZOOM[stage]})` : undefined, transformOrigin: getFocus(game.Id, number) }}
                            />
                        </div>
                        {Answer && story && <div className='memoryGameCaption'>{getStoryText(story)}</div>}
                    </div>
                    {!Answer && PhotoCount > 1 && (
                        <div className='memoryGamePhoto'>
                            <div className='memoryGameFrame'>
                                <GamePhoto gameId={game.Id} number={number} photo={1} isExtra={isExtra} />
                            </div>
                        </div>
                    )}
                </div>
            )}

            {Options && (
                <>
                    {!Answer && <h2>{globalize.translate(`MemoryGame${Kind}`, Subject || '')}</h2>}
                    {Answer && <h2 role='status'>{getCheer(game.Questions[number], number)}</h2>}
                    <div className='memoryGameOptions'>
                        {Options.map((option, i) => getOption(i, getOptionText(option)))}
                    </div>
                </>
            )}

            {!Answer && !!helps.length && (
                <div className='memoryGameHelp'>
                    {helps.includes('Drop') && <Button size='small' disabled={isDisabled} onClick={onDrop}>{globalize.translate('MemoryGameDrop')}</Button>}
                    {helps.includes('Peek') && <Button size='small' disabled={isDisabled} onClick={onPeek}>{globalize.translate('MemoryGamePeek')}</Button>}
                    <p>{globalize.translate('MemoryGameHelpCost', HELP_COST)}</p>
                </div>
            )}

            {Answer && (
                <div className='memoryGameAnswer'>
                    {!Options && <h2 role='status'>{getCheer(game.Questions[number], number)}</h2>}
                    {!!story?.ItemIds.length && (
                        <>
                            <Button size='small' disabled={isHiding || isHidden} onClick={onLeaveOut}>{globalize.translate('MemoryGameLeaveOut')}</Button>
                            <Button size='small' onClick={onOpen}>
                                {globalize.translate(story.ItemIds.length > 1 ? 'MemoryGameOpen' : 'MemoryGameOpenPhoto')}
                            </Button>
                        </>
                    )}
                    <Button variant='contained' size='large' onClick={onNext}>
                        {globalize.translate(number < game.Questions.length - 1 ? 'MemoryGameNext' : 'MemoryGameFinish')}
                    </Button>
                </div>
            )}
        </div>
    );
};

export default GameQuestion;
