import classNames from 'classnames';
import React, { type FC, useCallback, useEffect, useRef, useState } from 'react';

import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import GamePhoto from './GamePhoto';
import GameScreen from './GameScreen';
import { getCheer, getOptionText, getStoryText } from './gameText';
import { openMemory } from './openMemory';
import { useHideMemory } from './useMemories';
import type { Game, Help } from './useMemoryGame';

/** How large the detail is at each stage of a zoomed photo. */
const ZOOM = [ 9, 6, 4, 2.5, 1.5 ];
const STAGE_SECONDS = 5;
const HELP_COST = 2;

const DOOR_ICONS: Record<string, string> = { Day: 'today', Visit: 'repeat', Time: 'schedule', When: 'date_range', Once: 'place' };
/** Longer titles get smaller letters. */
const LONG_OPTION = 20;
/** Three options as short as this fit next to each other. */
const SHORT_OPTION = 9;

/** A place in the photo that stays the same while it zooms out. */
const getFocus = (id: string, number: number) => {
    const seed = [ ...id ].reduce((sum, letter) => (sum * 31 + letter.charCodeAt(0)) % 9973, number * 577);
    return `${25 + seed % 51}% ${35 + seed % 41}%`;
};

interface GameQuestionProps {
    game: Game
    number: number
    isPending: boolean
    onGuess: (option: number, stage: number) => void
    onHelp: (help: Help) => void
    onNext: () => void
}

const GameQuestion: FC<GameQuestionProps> = ({ game, number, isPending, onGuess, onHelp, onNext }) => {
    const { Kind, PhotoCount, Subject, Options, Dropped, Help: helps, IsAgain, Answer } = game.Questions[number];
    const { user } = useApi();
    const { mutate: hide, isSuccess: isHidden, isPending: isHiding } = useHideMemory();
    const photoRef = useRef<HTMLDivElement>(null);
    const [ isLoaded, setIsLoaded ] = useState(false);
    const [ image, setImage ] = useState<{ url: string, isTall: boolean }>();
    const [ stage, setStage ] = useState(0);

    const isZooming = Kind === 'Zoomed' && !Answer;
    useEffect(() => {
        if (!isZooming || !isLoaded || stage >= ZOOM.length - 1) return;
        const timer = setTimeout(() => setStage(stage + 1), STAGE_SECONDS * 1000);
        return () => clearTimeout(timer);
    }, [ isLoaded, isZooming, stage ]);

    const onLoad = useCallback((photo?: HTMLImageElement) => {
        setIsLoaded(true);
        if (photo) setImage({ url: photo.src, isTall: photo.naturalHeight > photo.naturalWidth });
    }, []);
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

    const isDoor = Kind === 'Door';
    const texts = Options?.map(getOptionText);
    const getOption = (option: number, content: React.ReactNode, className?: string) => {
        const isRight = Answer?.CorrectOption === option;
        const isWrong = !!Answer && !isRight && Answer.Option === option;
        return (
            <button
                key={option}
                type='button'
                value={option}
                disabled={isDisabled || option === Dropped}
                aria-label={Options ? undefined : [ globalize.translate('MemoryGameNumber', option + 1, PhotoCount), Answer && getStoryText(Answer.Stories[option]) ].filter(Boolean).join(', ')}
                className={classNames('memoryGameOption', className, { right: isRight, wrong: isWrong, dropped: option === Dropped })}
                onClick={onOption}
            >
                {content}
                {isRight && <span className='memoryGameMark material-icons check' aria-hidden='true' />}
                {isWrong && <span className='memoryGameMark material-icons close' aria-hidden='true' />}
            </button>
        );
    };

    return (
        <GameScreen
            className={classNames({ tall: image?.isTall && PhotoCount === 1, several: PhotoCount > 1, answered: Answer, door: isDoor, waiting: !isLoaded && !isDoor })}
            number={number}
            count={game.Questions.length}
            // The colors of a zoomed photo are part of the answer
            background={isZooming ? undefined : image?.url}
            action={!!story?.ItemIds.length && (
                <button type='button' className='memoryGameLeaveOut' disabled={isHiding || isHidden} onClick={onLeaveOut}>
                    {globalize.translate('MemoryGameLeaveOut')}
                </button>
            )}
        >
            {!isDoor && (
                <div className='memoryGameStage' ref={photoRef}>
                    {Options ? Array.from({ length: PhotoCount }, (_, photo) => (
                        <div key={photo} className='memoryGameFrame'>
                            <GamePhoto
                                gameId={game.Id}
                                number={number}
                                photo={photo}
                                onDone={photo ? undefined : onLoad}
                                style={Kind === 'Zoomed' ? { transform: `scale(${isZooming ? ZOOM[stage] : 1})`, transformOrigin: getFocus(game.Id, number) } : undefined}
                            />
                        </div>
                    )) : (
                        <div className='memoryGamePictures'>
                            {Array.from({ length: PhotoCount }, (_, photo) => getOption(photo, (
                                <>
                                    <GamePhoto gameId={game.Id} number={number} photo={photo} onDone={onLoad} />
                                    {Answer && <span className='memoryGameCaption'>{getStoryText(Answer.Stories[photo])}</span>}
                                </>
                            ), 'memoryGamePicture'))}
                        </div>
                    )}
                </div>
            )}

            <div className='memoryGamePanel'>
                <div className='memoryGameAsk'>
                    {Answer ? (
                        <div role='status'>
                            <p>{getCheer(game.Questions[number], number)}</p>
                            <h1>{story && getStoryText(story)}</h1>
                        </div>
                    ) : (
                        <>
                            {IsAgain && <p>{globalize.translate('MemoryGameAgain')}</p>}
                            <h1>{globalize.translate(`MemoryGame${Kind}`, Subject || '')}</h1>
                        </>
                    )}
                </div>

                {texts && (
                    <div className={classNames('memoryGameOptions', { three: texts.length === 3 && texts.every(text => text.length <= SHORT_OPTION) })}>
                        {texts.map((text, i) => getOption(i, (
                            <>
                                {isDoor && <span className={`material-icons ${DOOR_ICONS[Options![i].Door!] ?? 'photo_library'}`} aria-hidden='true' />}
                                <span className='memoryGameOptionText'>{text}</span>
                            </>
                        ), !isDoor && text.length > LONG_OPTION ? 'long' : undefined))}
                    </div>
                )}

                {!Answer && !isDoor && (
                    <div className='memoryGameActions memoryGameHelp'>
                        {helps.map(help => (
                            <button key={help} type='button' disabled={isDisabled} onClick={help === 'Drop' ? onDrop : onPeek}>
                                <span className={`material-icons ${help === 'Drop' ? 'remove_circle_outline' : 'photo_library'}`} aria-hidden='true' />
                                <span>
                                    {globalize.translate(`MemoryGame${help}`)}
                                    <small>{globalize.translate('MemoryGameHelpCost', HELP_COST)}</small>
                                </span>
                            </button>
                        ))}
                    </div>
                )}

                {Answer && (
                    <div className='memoryGameActions memoryGameAnswer'>
                        {!!story?.ItemIds.length && (
                            <button type='button' className='memoryGameButton' onClick={onOpen}>
                                {globalize.translate(story.ItemIds.length > 1 ? 'MemoryGameOpen' : 'MemoryGameOpenPhoto')}
                            </button>
                        )}
                        <button type='button' className='memoryGameButton main' onClick={onNext}>
                            {globalize.translate(number < game.Questions.length - 1 ? 'MemoryGameNext' : 'MemoryGameFinish')}
                        </button>
                    </div>
                )}
            </div>
        </GameScreen>
    );
};

export default GameQuestion;
