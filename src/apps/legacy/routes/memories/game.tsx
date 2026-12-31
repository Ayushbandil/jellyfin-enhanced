import React, { type FC, useCallback, useState } from 'react';

import Loading from 'components/loading/LoadingComponent';
import GameQuestion from 'components/memories/GameQuestion';
import GameResult from 'components/memories/GameResult';
import { type Guess, type Help, useMemoryGame, useMemoryMove } from 'components/memories/useMemoryGame';
import Page from 'components/Page';
import globalize from 'lib/globalize';

import 'components/memories/memories.scss';

/** Photos to guess, with the points after every five of them. */
const MemoryGamePage: FC = () => {
    const { data: game, isPending, isError } = useMemoryGame();
    const { mutate, isPending: isSending } = useMemoryMove();
    // The answered question that is still on the screen
    const [ shown, setShown ] = useState<number>();

    const open = game?.Questions.findIndex(question => !question.Answer) ?? -1;
    const number = shown ?? open;
    const question = game?.Questions[number]?.Key ?? '';

    const onGuess = useCallback((guess: Guess) => {
        // Stays here when the answer arrives
        setShown(number);
        mutate({ number, question, guess }, {
            onSuccess: next => setShown(next.Questions[number]?.Answer ? number : undefined),
            onError: () => setShown(undefined)
        });
    }, [ mutate, number, question ]);
    const onHelp = useCallback((help: Help) => mutate({ number, question, help }), [ mutate, number, question ]);
    const onNext = useCallback(() => setShown(undefined), []);
    const onMore = useCallback(() => mutate(null, { onSuccess: () => setShown(undefined) }), [ mutate ]);

    return (
        <Page
            id='memoryGamePage'
            title={globalize.translate('MemoryGame')}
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
                        key={game.Id + number}
                        game={game}
                        number={number}
                        isPending={isSending}
                        onGuess={onGuess}
                        onHelp={onHelp}
                        onNext={onNext}
                    />
                ) : (
                    <GameResult game={game} isPending={isSending} onNext={onMore} />
                ))}
            </div>
        </Page>
    );
};

export default MemoryGamePage;
