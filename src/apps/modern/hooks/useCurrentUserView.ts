import type { BaseItemDto } from '@jellyfin/sdk/lib/generated-client/models/base-item-dto';
import { CollectionType } from '@jellyfin/sdk/lib/generated-client/models/collection-type';
import { useMemo } from 'react';
import { useLocation, useSearchParams } from 'react-router-dom';

import { MetaView } from 'apps/modern/constants/metaView';
import { useAncestors } from 'apps/modern/features/libraries/hooks/api/useAncestors';
import { isDetailsPath, isLibraryPath } from 'apps/modern/features/libraries/utils/path';
import useCurrentTab from 'hooks/useCurrentTab';

import { isOnTrail, type LibraryTrail } from './useLibraryTrail';

const HOME_PATH = '/home';
const LIST_PATH = '/list';

/** Gets the user view that the current page belongs to, including pages of nested folders and items. */
export const useCurrentUserView = (userViews?: BaseItemDto[], trail?: LibraryTrail) => {
    const { pathname } = useLocation();
    const [ searchParams ] = useSearchParams();
    const { activeTab } = useCurrentTab();

    const isUserViewPath = isDetailsPath(pathname) || isLibraryPath(pathname) || [ HOME_PATH, LIST_PATH ].includes(pathname);
    const collectionType = searchParams.get('collectionType');
    const viewId = searchParams.get('topParentId') || searchParams.get('parentId');
    // eslint-disable-next-line sonarjs/different-types-comparison
    const directView = userViews?.find(({ Id }) => Id === viewId);

    // Folders and items are only linked to their library by their ancestors
    const itemId = searchParams.get('id') || viewId || undefined;
    const { data: ancestors } = useAncestors({
        itemId: isUserViewPath && !directView ? itemId : undefined
    });

    return useMemo(() => {
        if (!isUserViewPath) return undefined;

        if (collectionType === CollectionType.Livetv) {
            return userViews?.find(({ CollectionType: type }) => type === CollectionType.Livetv);
        }

        if (pathname === HOME_PATH) {
            return activeTab === 1 ? MetaView.Favorites : undefined;
        }

        if (directView) return directView;

        const ancestorIds = ancestors?.map(({ Id }) => Id) ?? [];
        const trailView = isOnTrail(trail, itemId, ancestorIds)
            && userViews?.find(({ Id }) => Id === trail?.libraryId);

        return trailView || userViews?.find(({ Id }) => ancestorIds.includes(Id));
    }, [ activeTab, ancestors, collectionType, directView, isUserViewPath, itemId, pathname, trail, userViews ]);
};
