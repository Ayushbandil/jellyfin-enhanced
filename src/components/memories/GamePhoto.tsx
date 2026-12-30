import React, { type FC, useCallback } from 'react';

import globalize from 'lib/globalize';

import { usePicture } from './useMemories';

interface GamePhotoProps {
    /** Changes with the round, because the address of a photo says nothing about it. */
    gameId: string
    number: number
    photo?: number
    isExtra: boolean
    style?: React.CSSProperties
    onDone?: () => void
}

/** A photo of a question. */
const GamePhoto: FC<GamePhotoProps> = ({ gameId, number, photo = 0, isExtra, style, onDone }) => {
    const { url, isError } = usePicture(`/Memories/Game/${number}/Photo?photo=${photo}&extra=${isExtra}&round=${gameId}`);
    // A photo that can't be shown should not end the game
    const onLoad = useCallback(() => onDone?.(), [ onDone ]);
    React.useEffect(() => {
        if (isError) onDone?.();
    }, [ isError, onDone ]);

    if (isError) return <p>{globalize.translate('ErrorDefault')}</p>;
    return url ? <img className='memoryImage' src={url} alt='' onLoad={onLoad} style={style} /> : null;
};

export default GamePhoto;
