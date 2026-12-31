import type { UserDto } from '@jellyfin/sdk/lib/generated-client/models/user-dto';
import { isAxiosError } from 'axios';

import globalize from 'lib/globalize';
import { ServerConnections } from 'lib/jellyfin-apiclient';

// The SDK doesn't know these additions of this server

export interface FilePolicy {
    EnableFileOrganizing?: boolean
    EnableFileDeletion?: boolean
    EnableFileErasing?: boolean
    FileManagementFolders?: string[]
}

export interface FileCheck {
    Files: number
    Folders: number
    Bytes: number
    Confirm?: string | null
    Conflicts: string[]
    Problems: { Name: string, Problem: string }[]
    Gains: string[]
    Loses: string[]
    IsOtherDrive: boolean
}

export type FileOperationKind = 'Delete' | 'PutBack' | 'Erase' | 'Move' | 'Rename' | 'NewFolder' | 'MoveUploads' | 'Undo';

export interface FileEntry {
    Name: string
    IsFolder: boolean
    From: string
    To?: string | null
    NewName?: string | null
    ItemId?: string | null
    Error?: string | null
}

export interface FileOperation {
    Id: string
    Kind: FileOperationKind
    User: string
    Time: string
    CanUndo: boolean
    IsUndone: boolean
    Done: number
    Total: number
    Entries: FileEntry[]
}

export interface DeletedFile {
    Id: string
    Name: string
    Place: string
    User: string
    Time: string
    IsFolder: boolean
    Files: number
    Bytes: number
    IsOriginal: boolean
    IsAvailable: boolean
    Path?: string | null
}

export interface DeletedFiles {
    Files: DeletedFile[]
    CanPutBack: boolean
    CanErase: boolean
    Drives: string[]
}

export interface FileJob {
    Id: string
    State: 'Waiting' | 'Running' | 'Finished'
    Percent: number
    Error?: string | null
    Result?: FileOperation | null
}

const getPolicy = (user?: UserDto | null) => (user?.Policy ?? {}) as FilePolicy;

/** Whether a user can move, rename and make folders somewhere. */
export const canOrganizeFiles = (user?: UserDto | null) => !!getPolicy(user).EnableFileOrganizing;

/** Whether a user can delete library files somewhere. */
export const canDeleteFiles = (user?: UserDto | null) => !!getPolicy(user).EnableFileDeletion;

/** Whether a user can open the page with deleted files and the history. */
export const canSeeFilesPage = (user?: UserDto | null) => (
    canOrganizeFiles(user) || canDeleteFiles(user) || !!getPolicy(user).EnableFileErasing
);

/** Whether a user can open the list of deleted files. */
export const canSeeDeletedFiles = (user?: UserDto | null) => canDeleteFiles(user) || !!getPolicy(user).EnableFileErasing;

/**
 * Whether the user can rename and move an item. The main folder of a library stays, but folders can be made in it.
 * A folder with the main folder of a library in it stays too: the server says so with CanDelete, which counts for the same libraries.
 */
export const canMoveItem = (item: { Type?: string, CanOrganize?: boolean, CanDelete?: boolean | null, IsFolder?: boolean | null }, user?: UserDto | null) => (
    !!item.CanOrganize && item.Type !== 'CollectionFolder' && item.Type !== 'UserView'
    && !(item.IsFolder && item.CanDelete === false && canDeleteFiles(user))
);

/** Sends a request to the file manager of the server. */
export async function requestFiles<T>(serverId: string, method: 'GET' | 'POST' | 'DELETE', path: string, data?: unknown): Promise<T> {
    const api = ServerConnections.getApi(serverId);
    if (!api) throw new Error('No Api instance available');

    const response = await api.axiosInstance.request<T>({
        method,
        url: api.getUri(`/Files/${path}`),
        data,
        headers: { Authorization: api.authorizationHeader }
    });
    return response.data;
}

/** Gets what the server says about an error. */
export function getFileError(error: unknown): string {
    const message = isAxiosError<{ Message?: string }>(error) ? error.response?.data?.Message : undefined;
    return message || globalize.translate('ErrorDefault');
}
