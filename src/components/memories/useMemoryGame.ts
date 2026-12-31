import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';

import toast from 'components/toast/toast';
import globalize from 'lib/globalize';

import { useRequest } from './useMemories';

/** What is behind a photo. */
export interface Story {
    Title?: string | null
    /** Missing if the user can't open the photo any more. */
    Start?: string | null
    HasDay: boolean
    ItemIds: string[]
}

export interface Answer {
    Points: number
    Option: number
    CorrectOption: number
    Stories: Story[]
}

/** One of these is there. */
export interface Option {
    Title?: string | null
    Visit?: number | null
    /** A month or a day, like 2026-12 or 2026-12-30. */
    Date?: string | null
    Hour?: number | null
    Door?: string | null
}

export type Help = 'Drop' | 'Peek';

export interface Question {
    Kind: 'Trip' | 'When' | 'Zoomed' | 'Day' | 'Visit' | 'Time' | 'Odd' | 'First' | 'Door' | 'Once'
    PhotoCount: number
    /** The event or place that the question is about. */
    Subject?: string | null
    /** Without options, the photos are the options. */
    Options?: Option[] | null
    Dropped?: number | null
    Help: Help[]
    IsAgain: boolean
    Answer?: Answer | null
}

export interface Game {
    Id: string
    IsReady: boolean
    Streak: number
    /** The points of all rounds. */
    Points: number
    Questions: Question[]
}

interface Move {
    number: number
    guess?: { Option: number, Stage: number }
    help?: Help
}

export interface Score {
    Name: string
    Points: number
    IsMe: boolean
}

const getKey = (userId: string | undefined) => [ 'User', userId, 'MemoryGame', new Date().toDateString() ];
const SCORES_KEY = 'MemoryScores';

/** Gets the open round. */
export const useMemoryGame = () => {
    const { userId, isEnabled, request } = useRequest();
    return useQuery({
        queryKey: getKey(userId),
        queryFn: ({ signal }) => request<Game>('get', '/Memories/Game', { signal }),
        refetchInterval: ({ state }) => (state.data?.IsReady === false ? 5000 : false),
        enabled: isEnabled
    });
};

/** Gets the points of everyone who has played. */
export const useMemoryScores = () => {
    const { userId, isEnabled, request } = useRequest();
    return useQuery({
        queryKey: [ 'User', userId, SCORES_KEY ],
        queryFn: ({ signal }) => request<Score[]>('get', '/Memories/Scores', { signal }),
        staleTime: 0,
        enabled: isEnabled
    });
};

/** Answers a question or gets help with it. Without a move, the next round starts. */
export const useMemoryMove = () => {
    const { userId, request } = useRequest();
    const queryClient = useQueryClient();
    return useMutation({
        mutationFn: (move: Move | null) => {
            if (!move) return request<Game>('post', '/Memories/Game');
            const path = `/Memories/Game/${move.number}` + (move.help ? `/Help/${move.help}` : '');
            return request<Game>('post', path, { data: move.guess });
        },
        onSuccess: (game, move) => {
            queryClient.setQueryData(getKey(userId), game);
            if (move?.guess) void queryClient.invalidateQueries({ queryKey: [ 'User', userId, SCORES_KEY ] });
        },
        onError: () => toast(globalize.translate('ErrorDefault'))
    });
};
