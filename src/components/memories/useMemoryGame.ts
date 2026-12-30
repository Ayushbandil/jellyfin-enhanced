import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import toast from 'components/toast/toast';
import globalize from 'lib/globalize';

import { useRequest } from './useMemories';

export interface Answer {
    Points: number
    Option?: number | null
    CorrectOption?: number | null
    Month?: string | null
    Title?: string | null
    /** Missing if the user can't open the photo any more. */
    Start?: string | null
    HasDay: boolean
    ItemIds: string[]
}

export interface Question {
    Kind: 'Trip' | 'When' | 'Zoomed'
    Options?: string[] | null
    Answer?: Answer | null
}

export interface Game {
    Id: string
    IsReady: boolean
    Streak: number
    FirstMonth?: string | null
    LastMonth?: string | null
    Questions: Question[]
}

export interface Guess {
    Option?: number
    Month?: string
    Stage: number
}

const getKey = (userId: string | undefined, isExtra: boolean) => [ 'User', userId, 'MemoryGame', isExtra ? 'extra' : new Date().toDateString() ];

/** Gets the round of today, or the one for practice. */
export const useMemoryGame = (isExtra = false) => {
    const { userId, isEnabled, request } = useRequest();
    return useQuery({
        queryKey: getKey(userId, isExtra),
        queryFn: ({ signal }) => request<Game>('get', '/Memories/Game', { params: { extra: isExtra }, signal }),
        refetchInterval: ({ state }) => (state.data?.IsReady === false ? 5000 : false),
        enabled: isEnabled
    });
};

/** Answers a question, or starts another round for practice if there is no number. */
export const useMemoryGuess = (isExtra: boolean) => {
    const { userId, request } = useRequest();
    const queryClient = useQueryClient();
    return useMutation({
        mutationFn: (guess: { number: number, data: Guess } | null) => (guess ?
            request<Game>('post', `/Memories/Game/${guess.number}`, { params: { extra: isExtra }, data: guess.data }) :
            request<Game>('post', '/Memories/Game')),
        onSuccess: (game, guess) => queryClient.setQueryData(getKey(userId, isExtra || !guess), game),
        onError: () => toast(globalize.translate('ErrorDefault'))
    });
};
