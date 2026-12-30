import Button from '@mui/material/Button';
import Slider from '@mui/material/Slider';
import classNames from 'classnames';
import React, { type FC, useCallback, useEffect, useRef, useState } from 'react';

import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import { getDayText } from './memoryText';
import { openMemory } from './openMemory';
import { useHideMemory, usePicture } from './useMemories';
import type { Game, Guess } from './useMemoryGame';

/** How large the detail is at each stage of a zoomed photo. */
const ZOOM = [ 9, 6, 4, 2.5, 1.5 ];
const STAGE_SECONDS = 5;

const getMonthNumber = (month: string) => Number(month.slice(0, 4)) * 12 + Number(month.slice(5, 7)) - 1;
const getMonth = (number: number) => `${Math.floor(number / 12)}-${String(number % 12 + 1).padStart(2, '0')}`;
const getMonthText = (month: string) => getDayText(`${month}-01`, false);

const getValueText = (value: number) => getMonthText(getMonth(value));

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
    onGuess: (guess: Guess) => void
    onNext: () => void
}

const GameQuestion: FC<GameQuestionProps> = ({ game, number, isExtra, isPending, onGuess, onNext }) => {
    const { Kind, Options, Answer } = game.Questions[number];
    const { user } = useApi();
    const { mutate: hide } = useHideMemory();
    const photoRef = useRef<HTMLDivElement>(null);
    // The address says nothing about the photo. The round is in it because each round has other photos.
    const { url, isError } = usePicture(`/Memories/Game/${number}/Photo?extra=${isExtra}&round=${game.Id}`);
    const [ isLoaded, setIsLoaded ] = useState(false);
    const [ stage, setStage ] = useState(0);

    const first = getMonthNumber(game.FirstMonth!);
    const last = getMonthNumber(game.LastMonth!);
    const [ month, setMonth ] = useState(Math.round((first + last) / 2));

    // A photo that can't be shown should not end the game
    const isDisabled = isPending || !(isLoaded || isError);
    const isZooming = Kind === 'Zoomed' && !Answer;
    useEffect(() => {
        if (!isZooming || !isLoaded || stage >= ZOOM.length - 1) return;
        const timer = setTimeout(() => setStage(stage + 1), STAGE_SECONDS * 1000);
        return () => clearTimeout(timer);
    }, [ isLoaded, isZooming, stage ]);

    const onLoad = useCallback(() => setIsLoaded(true), []);
    const onOption = useCallback((event: React.MouseEvent<HTMLButtonElement>) => {
        onGuess({ Option: Number(event.currentTarget.value), Stage: stage });
    }, [ onGuess, stage ]);
    const onMonth = useCallback((_: Event, value: number | number[]) => setMonth(value as number), []);
    const onMonthGuess = useCallback(() => onGuess({ Month: getMonth(month), Stage: 0 }), [ month, onGuess ]);
    const onOpen = useCallback(() => {
        openMemory({
            itemIds: Answer!.ItemIds,
            serverId: user?.ServerId,
            card: photoRef.current!,
            onHideItem: ({ Id }) => hide({ hidden: { Type: 'Item', Key: Id }, isHidden: true })
        });
    }, [ Answer, hide, user?.ServerId ]);

    return (
        <div className='memoryGame'>
            <p className='memoryGameNumber'>{globalize.translate('MemoryGameNumber', number + 1, game.Questions.length)}</p>
            <div className='memoryGamePhoto' ref={photoRef}>
                {isError && <p>{globalize.translate('ErrorDefault')}</p>}
                {url && (
                    <div className='memoryGameFrame'>
                        <img
                            className='memoryImage'
                            src={url}
                            alt=''
                            onLoad={onLoad}
                            style={{ transform: isZooming ? `scale(${ZOOM[stage]})` : undefined, transformOrigin: getFocus(game.Id, number) }}
                        />
                    </div>
                )}
            </div>
            {!Answer && <h2>{globalize.translate(`MemoryGame${Kind}`)}</h2>}

            {Options && (
                <div className='memoryGameOptions'>
                    {Options.map((option, i) => (
                        <button
                            // The titles are all different
                            key={option}
                            type='button'
                            value={i}
                            disabled={!!Answer || isDisabled}
                            className={classNames('memoryGameOption', {
                                right: Answer && i === Answer.CorrectOption,
                                wrong: Answer && i === Answer.Option && i !== Answer.CorrectOption
                            })}
                            onClick={onOption}
                        >
                            {option}
                            {Answer && i === Answer.CorrectOption && <span className='material-icons check' aria-hidden='true' />}
                            {Answer && i === Answer.Option && i !== Answer.CorrectOption && <span className='material-icons close' aria-hidden='true' />}
                        </button>
                    ))}
                </div>
            )}

            {!Options && !Answer && (
                <div className='memoryGameMonth'>
                    <output>{getMonthText(getMonth(month))}</output>
                    <Slider
                        value={month}
                        min={first}
                        max={last}
                        onChange={onMonth}
                        aria-label={globalize.translate('MemoryGameWhen')}
                        getAriaValueText={getValueText}
                    />
                    <div className='memoryGameEnds'>
                        <span>{getMonthText(game.FirstMonth!)}</span>
                        <span>{getMonthText(game.LastMonth!)}</span>
                    </div>
                    <Button variant='contained' size='large' disabled={isDisabled} onClick={onMonthGuess}>
                        {globalize.translate('MemoryGameGuess')}
                    </Button>
                </div>
            )}

            {Answer && (
                <div className='memoryGameAnswer' role='status'>
                    <h2>{globalize.translate('MemoryGamePoints', Answer.Points)}</h2>
                    <p>
                        {[ Answer.Title, Answer.Start && getDayText(Answer.Start, Answer.HasDay) ].filter(Boolean).join(', ')}
                        {Answer.Month && <><br />{globalize.translate('MemoryGameYourGuess', getMonthText(Answer.Month))}</>}
                    </p>
                    {!!Answer.ItemIds.length && (
                        <Button onClick={onOpen}>
                            {globalize.translate(Answer.ItemIds.length > 1 ? 'MemoryGameOpen' : 'MemoryGameOpenPhoto')}
                        </Button>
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
