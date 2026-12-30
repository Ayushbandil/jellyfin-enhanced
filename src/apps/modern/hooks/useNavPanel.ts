import type { Theme } from '@mui/material/styles';
import useMediaQuery from '@mui/material/useMediaQuery';
import { useCallback, useState } from 'react';

import layoutManager from 'components/layoutManager';
import appSettings from 'scripts/settings/appSettings';

const SETTING_KEY = 'navPanelOpen';

/**
 * State of the docked navigation panel. The panel is docked beside the page on wide screens, where it can be hidden.
 * The choice is remembered per device.
 */
export const useNavPanel = () => {
    const isLargeScreen = useMediaQuery((t: Theme) => t.breakpoints.up('lg'), { noSsr: true });
    const [ isPanelOpen, setIsPanelOpen ] = useState(() => appSettings.get(SETTING_KEY) !== 'false');

    const togglePanel = useCallback(() => {
        setIsPanelOpen(!isPanelOpen);
        appSettings.set(SETTING_KEY, (!isPanelOpen).toString());
    }, [ isPanelOpen ]);

    return {
        /** The screen is wide enough to show the panel beside the page. */
        isDockable: isLargeScreen && !layoutManager.tv,
        isPanelOpen,
        togglePanel
    };
};
