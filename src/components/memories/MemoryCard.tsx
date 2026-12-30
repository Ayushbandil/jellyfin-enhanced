import React, { type FC, useCallback, useRef } from 'react';

import actionSheet from 'components/actionSheet/actionSheet';
import { playbackManager } from 'components/playback/playbackmanager';
import { hideCurtain, showCurtain } from 'components/slideshow/galleryCurtain';
import { allowPlayback } from 'components/slideshow/galleryVideo';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import { getHideText, getReason, getTitles } from './memoryText';
import { type Memory, useHideMemory, useMemoryCover } from './useMemories';

import './memories.scss';

interface MemoryCardProps {
    memory: Memory
    /** The day that the memory looks back from. */
    today: Date
}

/** The picture and title of a memory. A tap opens its photos and videos in the gallery. */
const MemoryCard: FC<MemoryCardProps> = ({ memory, today }) => {
    const { user } = useApi();
    const cover = useMemoryCover(memory.CoverId, memory.CoverTag);
    const cardRef = useRef<HTMLDivElement>(null);
    const { mutate: hide } = useHideMemory();
    const { title, date } = getTitles(memory);

    const onOpen = useCallback(() => {
        // This has to happen during the tap, see galleryVideo
        allowPlayback();
        showCurtain(cardRef.current!);
        playbackManager.playInGallery({ Id: memory.ItemIds[0], ServerId: user?.ServerId }, {
            ItemIds: memory.ItemIds,
            OnHideItem: ({ Id }: { Id: string }) => hide({ hidden: { Type: 'Item', Key: Id }, isHidden: true })
        }).catch(hideCurtain);
    }, [ hide, memory.ItemIds, user?.ServerId ]);

    const onMenu = useCallback((event: React.MouseEvent) => {
        actionSheet.show({
            items: memory.Hide.map((hidden, i) => ({ id: String(i), name: getHideText(hidden), icon: 'visibility_off' })),
            positionTo: event.currentTarget
        }).then(id => {
            hide({ hidden: memory.Hide[Number(id)], isHidden: true });
        }).catch(() => {
            // The menu was closed
        });
    }, [ hide, memory.Hide ]);

    return (
        <div className='memoryCard' ref={cardRef}>
            <button type='button' className='memoryButton' onClick={onOpen}>
                {cover && <img className='memoryImage' src={cover} alt='' />}
                <span className='memoryText'>
                    <span className='memoryReason'>{getReason(memory, today)}</span>
                    <span className='memoryTitle'>{title}</span>
                    {date && <span className='memoryDate'>{date}</span>}
                </span>
            </button>
            <button type='button' className='memoryMenu' title={globalize.translate('ButtonMore')} aria-label={globalize.translate('ButtonMore')} onClick={onMenu}>
                <span className='material-icons more_vert' aria-hidden='true' />
            </button>
        </div>
    );
};

export default MemoryCard;
