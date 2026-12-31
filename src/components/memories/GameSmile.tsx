import React, { type FC, useCallback, useEffect, useState } from 'react';

import toast from 'components/toast/toast';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';

import GamePhoto from './GamePhoto';
import { getStoryText } from './gameText';
import type { Game, Story } from './useMemoryGame';

interface PhotoProps {
    game: Game
    number: number
    photo: number
    story: Story
}

const Photo: FC<PhotoProps> = ({ game, number, photo, story }) => {
    const { user } = useApi();
    const [ id ] = story.ItemIds;
    const [ isFavorite, setIsFavorite ] = useState(false);

    useEffect(() => {
        const apiClient = ServerConnections.getApiClient(user?.ServerId ?? '');
        if (!apiClient || !user?.Id) return;
        let isGone = false;
        apiClient.getItem(user.Id, id)
            .then(item => {
                if (!isGone) setIsFavorite(!!item.UserData?.IsFavorite);
            })
            .catch(() => {
                // The heart stays empty
            });
        return () => {
            isGone = true;
        };
    }, [ id, user?.Id, user?.ServerId ]);

    const onClick = useCallback(() => {
        const apiClient = ServerConnections.getApiClient(user?.ServerId ?? '');
        if (!apiClient || !user?.Id) return;
        const next = !isFavorite;
        setIsFavorite(next);
        apiClient.updateFavoriteStatus(user.Id, id, next).catch(() => {
            setIsFavorite(!next);
            toast(globalize.translate('ErrorDefault'));
        });
    }, [ id, isFavorite, user ]);

    const label = globalize.translate('MemoryGameFavorite', getStoryText(story));
    return (
        <div>
            <GamePhoto question={game.Questions[number].Key} number={number} photo={photo} />
            <button type='button' aria-pressed={isFavorite} aria-label={label} title={label} onClick={onClick}>
                <span className={`material-icons ${isFavorite ? 'favorite' : 'favorite_border'}`} aria-hidden='true' />
            </button>
        </div>
    );
};

/** The photos of the round once more, to keep the ones that made someone smile. */
const GameSmile: FC<{ game: Game }> = ({ game }) => {
    const photos = game.Questions.flatMap(({ Options, Lead, IsFinale, Answer }, number) => {
        // The finale has photos of the other questions
        if (IsFinale) return [];
        const photo = Options ? 0 : (Answer?.CorrectOption ?? 0) + Lead;
        const story = Answer?.Stories[photo];
        return story?.ItemIds.length ? [ { number, photo, story } ] : [];
    });

    return (
        <div className={`memoryGameSmile${photos.length % 2 ? '' : ' even'}`}>
            {photos.map(photo => <Photo key={photo.number} game={game} {...photo} />)}
        </div>
    );
};

export default GameSmile;
