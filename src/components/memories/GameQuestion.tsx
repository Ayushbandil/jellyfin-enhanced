import classNames from 'classnames';
import React, { type FC, useCallback, useEffect, useRef, useState } from 'react';

import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import GamePhoto from './GamePhoto';
import GameScreen from './GameScreen';
import GameSort from './GameSort';
import { getCheer, getOptionTexts, getQuestionText, getStoryText } from './gameText';
import { openMemory } from './openMemory';
import { useHideMemory } from './useMemories';
import type { Game, Guess, Help } from './useMemoryGame';

/** How large the detail is at each stage of a zoomed photo. */
const ZOOM = [ 9, 6, 4, 2.5, 1.5 ];
const STAGE_SECONDS = 8;
const HELP_COST = 2;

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
    onGuess: (guess: Guess) => void
    onHelp: (help: Help) => void
    onNext: () => void
}

const GameQuestion: FC<GameQuestionProps> = ({ game, number, isPending, onGuess, onHelp, onNext }) => {
    const question = game.Questions[number];
    const { Kind, PhotoCount, Lead, Wording, Options, Visits, Dropped, Help: helps, IsFinale, IsAgain, Answer } = question;
    const { user } = useApi();
    const { mutate: hide, isSuccess: isHidden, isPending: isHiding } = useHideMemory();
    const photoRef = useRef<HTMLDivElement>(null);
    const [ isLoaded, setIsLoaded ] = useState(false);
    const [ image, setImage ] = useState<{ url: string, isTall: boolean }>();
    const [ stage, setStage ] = useState(0);
    const [ order, setOrder ] = useState(() => Answer?.Order ?? Array.from({ length: PhotoCount }, (_, photo) => photo));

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
        onGuess({ Option: Number(event.currentTarget.value), Stage: stage });
    }, [ onGuess, stage ]);
    const onSorted = useCallback(() => onGuess({ Option: 0, Stage: 0, Order: order }), [ onGuess, order ]);
    const onDrop = useCallback(() => onHelp('Drop'), [ onHelp ]);
    const onPeek = useCallback(() => onHelp('Peek'), [ onHelp ]);

    const isDisabled = isPending || !!Answer || !isLoaded;
    // With several photos, the story is about the right one
    const story = Answer?.Stories[Options ? 0 : Answer.CorrectOption + Lead];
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

    const texts = getOptionTexts(question);
    const getOption = (option: number, content: React.ReactNode, className?: string) => {
        const isRight = Answer?.CorrectOption === option;
        const isWrong = !!Answer && !isRight && Answer.Option === option;
        return (
            <button
                key={option}
                type='button'
                value={option}
                disabled={isDisabled || option === Dropped}
                aria-label={Options ? undefined : [ globalize.translate('MemoryGameNumber', option + 1, PhotoCount - Lead), Answer && getStoryText(Answer.Stories[option + Lead]) ].filter(Boolean).join(', ')}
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
            className={classNames({ tall: image?.isTall && PhotoCount === 1, several: PhotoCount > 1, pair: Lead, answered: Answer, waiting: !isLoaded })}
            number={number}
            count={game.Count}
            // The colors of a zoomed photo are part of the answer
            background={isZooming ? undefined : image?.url}
            action={!!story?.ItemIds.length && (
                <button type='button' className='memoryGameLeaveOut' disabled={isHiding || isHidden} onClick={onLeaveOut}>
                    {globalize.translate('MemoryGameLeaveOut')}
                </button>
            )}
        >
            <div className='memoryGameStage' ref={photoRef}>
                {!isLoaded && <span className='memoryGameSpinner' aria-hidden='true' />}
                {Array.from({ length: Options ? PhotoCount : Lead }, (_, photo) => (
                    <div key={photo} className='memoryGameFrame'>
                        <GamePhoto
                            question={question.Key}
                            number={number}
                            photo={photo}
                            onDone={photo ? undefined : onLoad}
                            style={Kind === 'Zoomed' ? { transform: `scale(${isZooming ? ZOOM[stage] : 1})`, transformOrigin: getFocus(game.Id, number) } : undefined}
                        />
                    </div>
                ))}
                {Visits && <GameSort question={question} number={number} order={order} isDisabled={isDisabled} onChange={setOrder} onLoad={onLoad} />}
                {!Options && !Visits && (
                    <div className='memoryGamePictures'>
                        {Array.from({ length: PhotoCount - Lead }, (_, option) => getOption(option, (
                            <>
                                <GamePhoto question={question.Key} number={number} photo={option + Lead} onDone={Lead ? undefined : onLoad} />
                                {Answer && <span className='memoryGameCaption'>{(Lead && Answer.Stories[option + Lead].Title) || getStoryText(Answer.Stories[option + Lead])}</span>}
                            </>
                        ), 'memoryGamePicture'))}
                    </div>
                )}
            </div>

            <div className='memoryGamePanel'>
                <div className='memoryGameAsk'>
                    {Answer ? (
                        <div role='status'>
                            <p>{getCheer(question)}</p>
                            <h1>{Visits ? getQuestionText(question) : story && getStoryText(story)}</h1>
                        </div>
                    ) : (
                        <>
                            {IsFinale && <p>{globalize.translate(`MemoryGameFinale${Wording}`)}</p>}
                            {IsAgain && <p>{globalize.translate('MemoryGameAgain')}</p>}
                            <h1>{getQuestionText(question)}</h1>
                            {Visits && <p>{globalize.translate('MemoryGameSortHelp')}</p>}
                        </>
                    )}
                </div>

                {texts && (
                    <div className={classNames('memoryGameOptions', { list: Kind === 'Between', three: texts.length === 3 && texts.every(text => text.length <= SHORT_OPTION) })}>
                        {texts.map((text, i) => getOption(i, <span className='memoryGameOptionText'>{text}</span>, text.length > LONG_OPTION ? 'long' : undefined))}
                    </div>
                )}

                {!Answer && Visits && (
                    <div className='memoryGameActions'>
                        <button type='button' className='memoryGameButton main' disabled={isDisabled} onClick={onSorted}>
                            {globalize.translate('MemoryGameSortDone')}
                        </button>
                    </div>
                )}

                {!Answer && !Visits && (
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
                            {globalize.translate(number < game.Count - 1 ? 'MemoryGameNext' : 'MemoryGameFinish')}
                        </button>
                    </div>
                )}
            </div>
        </GameScreen>
    );
};

export default GameQuestion;
