import { queryOptions, useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import { useEffect, useState } from 'react';

import toast from 'components/toast/toast';
import { useApi } from 'hooks/useApi';
import globalize from 'lib/globalize';

export interface HiddenMemory {
    Type: string
    Key: string
    Name?: string | null
}

export interface Memory {
    Id: string
    Kind: 'OnThisDay' | 'ThisMonth' | 'ThenAndNow' | 'Tradition' | 'Surprise'
    Title?: string | null
    /** The first date, like 2026-12-30. */
    Start: string
    /** Whether the day is known, not only the month. */
    HasDay: boolean
    Years: number[]
    CoverId: string
    CoverTag?: string | null
    ItemIds: string[]
    VideoCount: number
    Hide: HiddenMemory[]
}

interface Memories {
    Date: string
    /** False while the server still collects the dates after a start. */
    IsReady: boolean
    Memories: Memory[]
}

const HIDDEN_KEY = 'HiddenMemories';
const MEMORIES_KEY = 'Memories';

/** Sends requests as the current user. The SDK does not know these paths. */
const useRequest = () => {
    const { api, user } = useApi();
    return {
        userId: user?.Id,
        isEnabled: !!api && !!user?.Id,
        request: async <T>(method: string, path: string, options?: object) => (
            await api!.axiosInstance.request<T>({
                method,
                url: api!.getUri(path),
                headers: { Authorization: api!.authorizationHeader },
                ...options
            })
        ).data
    };
};

/**
 * Gets the memories of a day.
 * @param date A date like 2026-12-30, or nothing for today on the server.
 */
export const useMemories = (date?: string) => {
    const { userId, isEnabled, request } = useRequest();
    return useQuery(queryOptions({
        queryKey: [ 'User', userId, MEMORIES_KEY, date ?? new Date().toDateString() ],
        queryFn: ({ signal }) => request<Memories>('get', '/Memories', { params: { date }, signal }),
        refetchInterval: ({ state }) => (state.data?.IsReady === false ? 5000 : false),
        staleTime: 10 * 60 * 1000,
        enabled: isEnabled
    }));
};

export const useHiddenMemories = () => {
    const { userId, isEnabled, request } = useRequest();
    return useQuery({
        queryKey: [ 'User', userId, HIDDEN_KEY ],
        queryFn: ({ signal }) => request<HiddenMemory[]>('get', '/Memories/Hidden', { signal }),
        enabled: isEnabled
    });
};

/** Hides something from the memories, or shows it again. */
export const useHideMemory = () => {
    const { userId, request } = useRequest();
    const queryClient = useQueryClient();
    return useMutation({
        mutationFn: ({ hidden, isHidden }: { hidden: HiddenMemory, isHidden: boolean }) => (isHidden ?
            request<void>('post', '/Memories/Hidden', { data: { Type: hidden.Type, Key: hidden.Key } }) :
            request<void>('delete', '/Memories/Hidden', { params: { type: hidden.Type, key: hidden.Key } })),
        onSuccess: (_, { isHidden }) => {
            toast(globalize.translate(isHidden ? 'MemoryHiddenMessage' : 'MemoryShownMessage'));
            return Promise.all([ MEMORIES_KEY, HIDDEN_KEY ].map(key => (
                queryClient.invalidateQueries({ queryKey: [ 'User', userId, key ] })
            )));
        },
        onError: () => toast(globalize.translate('ErrorDefault'))
    });
};

/** Loads a cover. It needs the sign-in of the user, which an image address does not send. */
export const useMemoryCover = (itemId: string, tag?: string | null) => {
    const { userId, isEnabled, request } = useRequest();
    const { data } = useQuery({
        queryKey: [ 'User', userId, 'MemoryCover', itemId, tag ],
        queryFn: ({ signal }) => request<Blob>('get', `/Memories/Cover/${itemId}`, { params: { tag }, responseType: 'blob', signal }),
        staleTime: Infinity,
        enabled: isEnabled
    });

    const [ url, setUrl ] = useState<string>();
    useEffect(() => {
        if (!data) return;
        const objectUrl = URL.createObjectURL(data);
        setUrl(objectUrl);
        return () => URL.revokeObjectURL(objectUrl);
    }, [ data ]);
    return url;
};
