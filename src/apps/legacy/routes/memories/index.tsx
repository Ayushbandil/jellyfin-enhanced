import ChevronLeft from '@mui/icons-material/ChevronLeft';
import ChevronRight from '@mui/icons-material/ChevronRight';
import Button from '@mui/material/Button';
import IconButton from '@mui/material/IconButton';
import React, { type FC, useCallback, useState } from 'react';

import Loading from 'components/loading/LoadingComponent';
import GameBanner from 'components/memories/GameBanner';
import GameScores from 'components/memories/GameScores';
import MemoryCard from 'components/memories/MemoryCard';
import { formatDay, getDayText, parseDay } from 'components/memories/memoryText';
import { type HiddenMemory, useHiddenMemories, useHideMemory, useMemories } from 'components/memories/useMemories';
import Page from 'components/Page';
import globalize from 'lib/globalize';

const HiddenItem: FC<{ hidden: HiddenMemory }> = ({ hidden }) => {
    const { mutate: hide, isPending } = useHideMemory();
    const onShow = useCallback(() => hide({ hidden, isHidden: false }), [ hidden, hide ]);
    const getName = () => {
        if (hidden.Type === 'Date') return getDayText(hidden.Key);
        if (!hidden.Name) return globalize.translate('MemoryNoAccess');
        return hidden.Type === 'Item' ? globalize.translate('MemoryPhoto', hidden.Name) : hidden.Name;
    };

    return (
        <li className='memoriesHiddenItem'>
            <span>{getName()}</span>
            <Button onClick={onShow} disabled={isPending}>{globalize.translate('MemoryShowAgain')}</Button>
        </li>
    );
};

/** The memories of a day, and what the user does not want to see in them. */
const MemoriesPage: FC = () => {
    // Without a day, the server says what today is
    const [ day, setDay ] = useState<string>();
    const { data, isPending, isError } = useMemories(day);
    const { data: hidden } = useHiddenMemories();
    const shownDay = day ?? data?.Date ?? formatDay(new Date());

    const move = useCallback((days: number) => {
        const date = parseDay(shownDay);
        date.setDate(date.getDate() + days);
        setDay(formatDay(date));
    }, [ shownDay ]);
    const onPrevious = useCallback(() => move(-1), [ move ]);
    const onNext = useCallback(() => move(1), [ move ]);
    const onToday = useCallback(() => setDay(undefined), []);

    return (
        <Page
            id='memoriesPage'
            title={globalize.translate('Memories')}
            className='mainAnimatedPage libraryPage noSecondaryNavPage allLibraryPage'
            isMenuButtonEnabled
        >
            <div className='padded-left padded-right padded-bottom-page'>
                <div className='memoriesDay'>
                    <IconButton color='inherit' title={globalize.translate('MemoryPreviousDay')} onClick={onPrevious}>
                        <ChevronLeft />
                    </IconButton>
                    <h1>{getDayText(shownDay)}</h1>
                    <IconButton color='inherit' title={globalize.translate('MemoryNextDay')} onClick={onNext}>
                        <ChevronRight />
                    </IconButton>
                    {day && <Button onClick={onToday}>{globalize.translate('MemoryOfToday')}</Button>}
                </div>

                {isPending && <Loading />}
                {isError && <p>{globalize.translate('ErrorDefault')}</p>}
                {data && !data.Memories.length && (
                    <p>{globalize.translate(data.IsReady ? 'MemoriesNone' : 'MemoriesPreparing')}</p>
                )}
                {!!data?.Memories.length && (
                    <div className='memoriesGrid'>
                        {data.Memories.map(memory => (
                            <MemoryCard key={memory.Id} memory={memory} today={parseDay(data.Date)} />
                        ))}
                    </div>
                )}

                <GameBanner memory={data?.Memories.at(-1)} />
                <GameScores />

                {!!hidden?.length && (
                    <div className='memoriesHidden'>
                        <h2>{globalize.translate('MemoriesHidden')}</h2>
                        <p className='secondary'>{globalize.translate('MemoriesHiddenHelp')}</p>
                        <ul className='memoriesHiddenList'>
                            {hidden.map(item => <HiddenItem key={item.Type + item.Key} hidden={item} />)}
                        </ul>
                    </div>
                )}
            </div>
        </Page>
    );
};

export default MemoriesPage;
