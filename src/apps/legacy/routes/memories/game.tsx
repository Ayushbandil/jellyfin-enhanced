import React, { type FC, useCallback, useState } from 'react';

import Loading from 'components/loading/LoadingComponent';
import GameQuestion from 'components/memories/GameQuestion';
import GameResult from 'components/memories/GameResult';
import { type Help, useMemoryGame, useMemoryMove } from 'components/memories/useMemoryGame';
import Page from 'components/Page';
import globalize from 'lib/globalize';

import 'components/memories/memories.scss';

/** Five photos a day to guess, and more rounds just for fun. */
const MemoryGamePage: FC = () => {
    const [ isExtra, setIsExtra ] = useState(false);
    const { data: game, isPending, isError } = useMemoryGame(isExtra);
    const { mutate, isPending: isSending } = useMemoryMove(isExtra);
    // The answered question that is still on the screen
    const [ shown, setShown ] = useState<number>();

    const open = game?.Questions.findIndex(question => !question.Answer) ?? -1;
    const number = shown ?? open;

    const onGuess = useCallback((option: number, stage: number) => {
        mutate({ number, guess: { Option: option, Stage: stage } }, {
            // Choosing the next question is no answer
            onSuccess: next => setShown(next.Questions[number].Answer ? number : undefined)
        });
    }, [ mutate, number ]);
    const onHelp = useCallback((help: Help) => mutate({ number, help }), [ mutate, number ]);
    const onNext = useCallback(() => setShown(undefined), []);
    const onExtra = useCallback(() => {
        mutate(null, { onSuccess: () => {
            setShown(undefined);
            setIsExtra(true);
        } });
    }, [ mutate ]);

    return (
        <Page
            id='memoryGamePage'
            title={globalize.translate(isExtra ? 'MemoryGameExtraTitle' : 'MemoryGame')}
            className='mainAnimatedPage libraryPage noSecondaryNavPage allLibraryPage'
        >
            <div className='padded-left padded-right padded-bottom-page'>
                {isPending && <Loading />}
                {isError && <p>{globalize.translate('ErrorDefault')}</p>}
                {game && !game.Questions.length && (
                    <p>{globalize.translate(game.IsReady ? 'MemoryGameNone' : 'MemoriesPreparing')}</p>
                )}
                {!!game?.Questions.length && (number >= 0 ? (
                    <GameQuestion
                        key={game.Id + number + (game.Questions[number].Kind === 'Door')}
                        game={game}
                        number={number}
                        isExtra={isExtra}
                        isPending={isSending}
                        onGuess={onGuess}
                        onHelp={onHelp}
                        onNext={onNext}
                    />
                ) : (
                    <GameResult game={game} isExtra={isExtra} isPending={isSending} onExtra={onExtra} />
                ))}
            </div>
        </Page>
    );
};

export default MemoryGamePage;
