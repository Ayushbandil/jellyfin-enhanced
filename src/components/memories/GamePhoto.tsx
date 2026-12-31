import React, { type FC, useCallback } from 'react';

import globalize from 'lib/globalize';

import { usePicture } from './useMemories';

interface GamePhotoProps {
    /** The key of the question, because the address of a photo says nothing about it. */
    question: string
    number: number
    photo?: number
    style?: React.CSSProperties
    /** Called with the picture, or without one if it can't be shown. */
    onDone?: (image?: HTMLImageElement) => void
}

/** A photo of a question. */
const GamePhoto: FC<GamePhotoProps> = ({ question, number, photo = 0, style, onDone }) => {
    const { url, isError } = usePicture(`/Memories/Game/${number}/Photo?photo=${photo}&key=${question}`);
    // A photo that can't be shown should not end the game
    const onLoad = useCallback((event: React.SyntheticEvent<HTMLImageElement>) => onDone?.(event.currentTarget), [ onDone ]);
    React.useEffect(() => {
        if (isError) onDone?.();
    }, [ isError, onDone ]);

    if (isError) return <p>{globalize.translate('ErrorDefault')}</p>;
    return url ? <img className='memoryImage' src={url} alt='' onLoad={onLoad} style={style} /> : null;
};

export default GamePhoto;
