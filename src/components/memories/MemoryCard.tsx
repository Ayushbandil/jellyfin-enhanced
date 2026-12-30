import React, { type FC, useCallback, useRef } from 'react';

import actionSheet from 'components/actionSheet/actionSheet';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

import { getHideText, getReason, getTitles } from './memoryText';
import { openMemory } from './openMemory';
import { type Memory, useHideMemory, usePicture } from './useMemories';

import './memories.scss';

interface MemoryCardProps {
    memory: Memory
    /** The day that the memory looks back from. */
    today: Date
}

/** The picture and title of a memory. A tap opens its photos and videos in the gallery. */
const MemoryCard: FC<MemoryCardProps> = ({ memory, today }) => {
    const { user } = useApi();
    const { url: cover } = usePicture(`/Memories/Cover/${memory.CoverId}?tag=${memory.CoverTag ?? ''}`);
    const cardRef = useRef<HTMLDivElement>(null);
    const { mutate: hide } = useHideMemory();
    const { title, date } = getTitles(memory);

    const onOpen = useCallback(() => {
        openMemory({
            itemIds: memory.ItemIds,
            serverId: user?.ServerId,
            card: cardRef.current!,
            onHideItem: ({ Id }) => hide({ hidden: { Type: 'Item', Key: Id }, isHidden: true })
        });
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
