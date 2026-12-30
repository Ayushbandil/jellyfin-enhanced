import React, { StrictMode, useCallback, useEffect, useRef, useState } from 'react';
import Box from '@mui/material/Box';
import { type Theme } from '@mui/material/styles';
import useMediaQuery from '@mui/material/useMediaQuery';
import { Outlet, useLocation } from 'react-router-dom';

import AppBody from 'components/AppBody';
import CustomCss from 'components/CustomCss';
import layoutManager from 'components/layoutManager';
import OffsetAppBar from 'components/OffsetAppBar';
import ThemeCss from 'components/ThemeCss';
import { useApi } from 'hooks/useApi';

import AppToolbar from './components/AppToolbar';
import AppDrawer, { isDrawerPath, NAV_PANEL_WIDTH } from './components/drawers/AppDrawer';
import LibraryToolbar from './features/libraries/components/LibraryToolbar';
import { LibraryProvider } from './features/libraries/hooks/useLibrary';
import { isLibraryPath } from './features/libraries/utils/path';
import { useLibraryTrail } from './hooks/useLibraryTrail';
import { useNavPanel } from './hooks/useNavPanel';

import './AppOverrides.scss';

export const Component = () => {
    const [ isDrawerActive, setIsDrawerActive ] = useState(false);
    const { user } = useApi();
    const location = useLocation();

    const isMediumScreen = useMediaQuery((t: Theme) => t.breakpoints.up('md'));
    const isDrawerAvailable = isDrawerPath(location.pathname) && Boolean(user) && !(layoutManager.tv && isMediumScreen);
    const trail = useLibraryTrail();
    const { isDockable, isPanelOpen, togglePanel } = useNavPanel();
    const isPanelVisible = isDrawerAvailable && isDockable && isPanelOpen;
    const isDrawerOpen = isDrawerActive && isDrawerAvailable && !isDockable;

    const onToggleDrawer = useCallback(() => {
        setIsDrawerActive(!isDrawerActive);
    }, [ isDrawerActive, setIsDrawerActive ]);

    // The menu button moves between the panel and the app bar, so keep the keyboard focus on it
    const isPanelToggled = useRef(false);
    const onTogglePanel = useCallback(() => {
        isPanelToggled.current = true;
        togglePanel();
    }, [ togglePanel ]);

    useEffect(() => {
        document.body.classList.toggle('withNavPanel', isPanelVisible);
        // Rows and lists measure their size when the window is resized
        window.dispatchEvent(new Event('resize'));

        if (isPanelToggled.current) {
            isPanelToggled.current = false;
            document.querySelector<HTMLElement>('.navPanelToggle')?.focus();
        }

        return () => {
            document.body.classList.remove('withNavPanel');
        };
    }, [ isPanelVisible ]);

    // Don't leave the overlay open for later when the window becomes wide enough for the panel
    useEffect(() => {
        if (isDockable) setIsDrawerActive(false);
    }, [ isDockable ]);

    return (
        <LibraryProvider>
            <Box
                sx={{
                    position: 'relative',
                    display: 'flex',
                    flexDirection: 'column',
                    height: '100%'
                }}
            >
                <StrictMode>
                    <OffsetAppBar
                        dense
                        sx={isPanelVisible ? {
                            width: `calc(100% - ${NAV_PANEL_WIDTH}px)`,
                            marginLeft: `${NAV_PANEL_WIDTH}px`
                        } : undefined}
                    >
                        <AppToolbar
                            isDrawerAvailable={isDrawerAvailable && !isPanelVisible}
                            isDrawerOpen={isDrawerOpen}
                            isDockable={isDockable}
                            isPanelVisible={isPanelVisible}
                            onDrawerButtonClick={isDockable ? onTogglePanel : onToggleDrawer}
                        />
                        {isLibraryPath(location.pathname) && <LibraryToolbar />}
                    </OffsetAppBar>

                    {
                        isDrawerAvailable && (isPanelVisible || !isDockable) && (
                            <AppDrawer
                                open={isDrawerOpen}
                                isDocked={isPanelVisible}
                                onClose={isPanelVisible ? onTogglePanel : onToggleDrawer}
                                onOpen={onToggleDrawer}
                                trail={trail}
                            />
                        )
                    }
                </StrictMode>

                <Box
                    component='main'
                    sx={{
                        position: 'relative',
                        width: isPanelVisible ? `calc(100% - ${NAV_PANEL_WIDTH}px)` : '100%',
                        marginLeft: isPanelVisible ? `${NAV_PANEL_WIDTH}px` : 0,
                        flexGrow: 1
                    }}
                >
                    <AppBody>
                        <Outlet />
                    </AppBody>
                </Box>
            </Box>
            <ThemeCss />
            <CustomCss />
        </LibraryProvider>
    );
};
