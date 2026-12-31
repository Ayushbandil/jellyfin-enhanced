import React, { type FC } from 'react';

import globalize from 'lib/globalize';

import { parseDay } from './memoryText';
import GameBanner from './GameBanner';
import MemoryCard from './MemoryCard';
import { useMemories } from './useMemories';

import './memories.scss';

/** The memories of today in a row, for the home page. */
const MemoriesSection: FC = () => {
    const { data } = useMemories();
    if (!data?.Memories.length) return null;

    return (
        <div className='verticalSection memoriesRow'>
            <div className='sectionTitleContainer sectionTitleContainer-cards padded-left'>
                <a href='#/memories' className='more button-flat button-flat-mini sectionTitleTextButton button-link emby-button'>
                    <h2 className='sectionTitle sectionTitle-cards'>{globalize.translate('Memories')}</h2>
                    <span className='material-icons chevron_right' aria-hidden='true' />
                </a>
            </div>
            <div className='memoriesScroller padded-left padded-right'>
                {data.Memories.map(memory => (
                    <MemoryCard key={memory.Id} memory={memory} today={parseDay(data.Date)} />
                ))}
            </div>
            <div className='padded-left padded-right'>
                <GameBanner memory={data.Memories.at(-1)} />
            </div>
        </div>
    );
};

export default MemoriesSection;
