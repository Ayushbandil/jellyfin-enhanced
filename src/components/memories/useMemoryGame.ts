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
    /** The month of the event that was chosen by mistake, like 2026-12. */
    Chosen?: string | null
    /** How many years ago the photo was taken in this week. */
    YearsAgo?: number | null
    Visit?: number | null
    VisitCount?: number | null
    /** The guessed and the right photo for each visit. */
    Order?: number[] | null
    CorrectOrder?: number[] | null
}

/** One of these is there. */
export interface Option {
    Title?: string | null
    Visit?: number | null
    /** A year, a month or a day, like 2026, 2026-12 or 2026-12-30. */
    Date?: string | null
    Hour?: number | null
    /** The day of a trip, from 1. */
    Day?: number | null
}

export type Help = 'Drop' | 'Peek';

export interface Question {
    /** Goes with every request, so that it is never for another question. */
    Key: string
    Kind: 'Trip' | 'When' | 'Zoomed' | 'Day' | 'Visit' | 'Time' | 'Odd' | 'First' | 'Once' | 'Latest' | 'Find' | 'SameTrip' | 'OddYear' | 'Year' | 'FirstVisit' | 'Between' | 'TripDay' | 'Visits'
    PhotoCount: number
    /** The number of photos at the start that are no option. */
    Lead: number
    /** The event, place or year that the question is about. */
    Subject?: string | null
    /** From 1 to 3. */
    Wording: number
    /** Without options, the photos are the options. */
    Options?: Option[] | null
    /** The visits that the photos belong to. At the start, the photos are in no special order. */
    Visits?: Option[] | null
    Dropped?: number | null
    Help: Help[]
    /** The photos are the ones of the questions before. */
    IsFinale: boolean
    IsAgain: boolean
    Answer?: Answer | null
}

export interface Game {
    Id: string
    IsReady: boolean
    Streak: number
    /** The points of all rounds. */
    Points: number
    /** The number of questions. The last one only comes after the others have an answer. */
    Count: number
    Questions: Question[]
}

export interface Guess {
    Option: number
    Stage: number
    Order?: number[]
}

interface Move {
    number: number
    question: string
    guess?: Guess
    help?: Help
}

export interface Score {
    Name: string
    Points: number
    IsMe: boolean
}

/** The last game is saved on the device, so a page of a newer version can find it. Change this name when Game or Question change. */
const GAME_KEY = 'MemoryGame2';
const getKey = (userId: string | undefined) => [ 'User', userId, GAME_KEY, new Date().toDateString() ];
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
            const path = `/Memories/Game/${move.number}` + (move.help ? `/Help/${move.help}` : '') + `?key=${move.question}`;
            return request<Game>('post', path, { data: move.guess });
        },
        onSuccess: (game, move) => {
            queryClient.setQueryData(getKey(userId), game);
            if (move?.guess) void queryClient.invalidateQueries({ queryKey: [ 'User', userId, SCORES_KEY ] });
        },
        onError: () => toast(globalize.translate('ErrorDefault'))
    });
};
