import React, { type FC, useCallback, useState } from 'react';

import toast from 'components/toast/toast';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';

import { getStoryText } from './gameText';
import { usePicture } from './useMemories';
import type { Game, Story } from './useMemoryGame';

const Heart: FC<{ story: Story }> = ({ story }) => {
    const { user } = useApi();
    const [ id ] = story.ItemIds;
    const { url } = usePicture(`/Memories/Cover/${id}`);
    const [ isFavorite, setIsFavorite ] = useState(false);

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
        <button type='button' aria-pressed={isFavorite} aria-label={label} title={label} onClick={onClick}>
            {url && <img className='memoryImage' src={url} alt='' />}
            <span className={`material-icons ${isFavorite ? 'favorite' : 'favorite_border'}`} aria-hidden='true' />
        </button>
    );
};

/** The photos of the round once more, to keep the ones that made someone smile. */
const GameSmile: FC<{ game: Game }> = ({ game }) => {
    const stories = game.Questions
        .map(({ Options, Answer }) => Answer?.Stories[Options ? 0 : Answer.CorrectOption])
        .filter((story): story is Story => !!story?.ItemIds.length);
    if (!stories.length) return null;

    return (
        <>
            <p>{globalize.translate('MemoryGameSmile')}</p>
            <div className='memoryGameSmile'>
                {stories.map(story => <Heart key={story.ItemIds[0]} story={story} />)}
            </div>
        </>
    );
};

export default GameSmile;
