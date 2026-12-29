import type { UserPolicy } from '@jellyfin/sdk/lib/generated-client/models/user-policy';

/** The storage for a new user's uploads in gigabytes. */
export const DEFAULT_UPLOAD_LIMIT = 50;

/** Wrong passwords before an account that can upload is locked, if the administrator did not choose a number. */
export const UPLOAD_LOGIN_ATTEMPTS = 5;

/** The parts of the user policy that the SDK does not know. */
export interface UploadPolicy {
    EnableContentUploading?: boolean
    UploadLimitGigabytes?: number
}

/** Copies the upload settings of a form to a user policy. */
export function setUploadPolicy(page: HTMLElement, policy: UserPolicy & UploadPolicy) {
    const limit = parseInt((page.querySelector('#txtUploadLimit') as HTMLInputElement).value, 10);
    policy.EnableContentUploading = (page.querySelector('.chkEnableUploading') as HTMLInputElement).checked;
    policy.UploadLimitGigabytes = limit > 0 ? limit : DEFAULT_UPLOAD_LIMIT;
}
