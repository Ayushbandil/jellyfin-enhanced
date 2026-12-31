import type { UserPolicy } from '@jellyfin/sdk/lib/generated-client/models/user-policy';

import type { FilePolicy } from 'components/files/fileApi';

const PERMISSIONS = [
    [ '.chkFileOrganizing', 'EnableFileOrganizing' ],
    [ '.chkFileDeletion', 'EnableFileDeletion' ],
    [ '.chkFileErasing', 'EnableFileErasing' ]
] as const;

const getInput = (page: HTMLElement, selector: string) => page.querySelector(selector) as HTMLInputElement;

const getFolders = (page: HTMLElement) => Array.from(page.querySelectorAll<HTMLInputElement>('.chkFileFolder'));

/** Whether a form lets the user change files. */
export const hasFilePermission = (page: HTMLElement) => PERMISSIONS.some(([ selector ]) => getInput(page, selector).checked);

/** Shows the libraries only when they matter. */
export function updateFilePermission(page: HTMLElement) {
    page.querySelector('.fileLibraries')?.classList.toggle('hide', !hasFilePermission(page));
    page.querySelector('.fileFolders')?.classList.toggle('hide', getInput(page, '.chkFileAllFolders').checked);
}

/** Shows the file settings of a user policy in a form. */
export function loadFilePolicy(page: HTMLElement, policy: UserPolicy & FilePolicy) {
    for (const [ selector, permission ] of PERMISSIONS) {
        getInput(page, selector).checked = !!policy[permission];
    }

    const folders = policy.FileManagementFolders ?? [];
    getInput(page, '.chkFileAllFolders').checked = !folders.length;
    for (const input of getFolders(page)) {
        input.checked = folders.includes(input.getAttribute('data-id') ?? '');
    }
    updateFilePermission(page);
}

const getChosenFolders = (page: HTMLElement) => (
    getFolders(page).filter(input => input.checked).map(input => input.getAttribute('data-id') ?? '')
);

/** Whether libraries are missing. An empty list would mean all of them. */
export const isFileLibraryMissing = (page: HTMLElement) => (
    hasFilePermission(page) && !getInput(page, '.chkFileAllFolders').checked && !getChosenFolders(page).length
);

/** Copies the file settings of a form to a user policy. */
export function setFilePolicy(page: HTMLElement, policy: UserPolicy & FilePolicy) {
    for (const [ selector, permission ] of PERMISSIONS) {
        policy[permission] = getInput(page, selector).checked;
    }
    policy.FileManagementFolders = getInput(page, '.chkFileAllFolders').checked ? [] : getChosenFolders(page);
}
