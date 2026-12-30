import Stack from '@mui/material/Stack';
import type { Theme } from '@mui/material/styles';
import useMediaQuery from '@mui/material/useMediaQuery';
import React, { type FC } from 'react';
import { useLocation } from 'react-router-dom';

import layoutManager from 'components/layoutManager';
import { appRouter, PUBLIC_PATHS } from 'components/router/appRouter';
import BaseToolbar from 'components/toolbar/AppToolbar';
import ServerButton from 'components/toolbar/ServerButton';

import RemotePlayButton from './RemotePlayButton';
import SyncPlayButton from './SyncPlayButton';
import SearchButton from './SearchButton';
import UserViewNav from './userViews/UserViewNav';

interface AppToolbarProps {
    isDrawerAvailable: boolean
    isDrawerOpen: boolean
    /** The navigation panel can be docked beside the page. */
    isDockable: boolean
    /** The navigation panel is shown beside the page. It includes the server button. */
    isPanelVisible: boolean
    onDrawerButtonClick: (event: React.MouseEvent<HTMLElement>) => void
}

const AppToolbar: FC<AppToolbarProps> = ({
    isDrawerAvailable,
    isDrawerOpen,
    isDockable,
    isPanelVisible,
    onDrawerButtonClick
}) => {
    const location = useLocation();
    const isMediumScreen = useMediaQuery((t: Theme) => t.breakpoints.up('md'));

    // The video osd does not show the standard toolbar
    if (location.pathname === '/video') return null;

    // Only show the back button in apps when appropriate
    const isBackButtonAvailable = window.NativeShell && appRouter.canGoBack(location.pathname);

    // Check if the current path is a public path to hide user content
    const isPublicPath = PUBLIC_PATHS.includes(location.pathname);

    return (
        <BaseToolbar
            buttons={!isPublicPath && (
                <>
                    <SyncPlayButton />
                    <RemotePlayButton />
                    <SearchButton />
                </>
            )}
            isDrawerAvailable={isDrawerAvailable}
            isDrawerOpen={isDrawerOpen}
            onDrawerButtonClick={onDrawerButtonClick}
            isBackButtonAvailable={isBackButtonAvailable}
            isUserMenuAvailable={!isPublicPath}
            // The menu button must stay in place when the panel is toggled
            className={isDockable && isDrawerAvailable ? 'navDockableToolbar padded-right' : 'padded-left padded-right'}
        >
            {!isPanelVisible && isMediumScreen && (
                <Stack
                    direction='row'
                    spacing={0.5}
                >
                    <ServerButton />

                    {layoutManager.tv && !isPublicPath && (
                        <UserViewNav />
                    )}
                </Stack>
            )}
        </BaseToolbar>
    );
};

export default AppToolbar;
