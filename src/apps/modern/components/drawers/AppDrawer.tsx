import React, { FC } from 'react';

import ResponsiveDrawer, { ResponsiveDrawerProps } from 'components/ResponsiveDrawer';

import type { LibraryTrail } from '../../hooks/useLibraryTrail';
import { ASYNC_USER_ROUTES } from '../../routes/asyncRoutes';
import { LEGACY_USER_ROUTES } from '../../routes/legacyRoutes';

import MainDrawerContent from './MainDrawerContent';

/** The width of the navigation panel when it is docked beside the page. */
export const NAV_PANEL_WIDTH = 256;

const DRAWERLESS_ROUTES = [
    'video' // video player
];

const MAIN_DRAWER_ROUTES = [
    ...ASYNC_USER_ROUTES,
    ...LEGACY_USER_ROUTES
].filter(route => !DRAWERLESS_ROUTES.includes(route.path));

/** Utility function to check if a path has a drawer. */
export const isDrawerPath = (path: string) => (
    MAIN_DRAWER_ROUTES.some(route => route.path === path || `/${route.path}` === path)
);

interface AppDrawerProps extends ResponsiveDrawerProps {
    trail?: LibraryTrail
}

const AppDrawer: FC<AppDrawerProps> = ({
    open = false,
    isDocked = false,
    onClose,
    onOpen,
    trail
}) => (
    <ResponsiveDrawer
        open={open}
        isDocked={isDocked}
        dockedWidth={NAV_PANEL_WIDTH}
        onClose={onClose}
        onOpen={onOpen}
    >
        <MainDrawerContent isDocked={isDocked} onClose={onClose} trail={trail} />
    </ResponsiveDrawer>
);

export default AppDrawer;
