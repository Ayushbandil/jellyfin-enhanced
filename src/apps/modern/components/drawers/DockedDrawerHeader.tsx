import MenuIcon from '@mui/icons-material/Menu';
import IconButton from '@mui/material/IconButton';
import Toolbar from '@mui/material/Toolbar';
import Tooltip from '@mui/material/Tooltip';
import React, { type FC } from 'react';

import ServerButton from 'components/toolbar/ServerButton';
import globalize from 'lib/globalize';

interface DockedDrawerHeaderProps {
    onClose: () => void
}

/** Header of the docked drawer. It matches the start of the app bar, so the menu button stays in place when toggled. */
const DockedDrawerHeader: FC<DockedDrawerHeaderProps> = ({
    onClose
}) => (
    <Toolbar
        variant='dense'
        disableGutters
        sx={{ paddingLeft: 1 }}
    >
        <Tooltip title={globalize.translate('MenuClose')}>
            <IconButton
                size='large'
                color='inherit'
                aria-label={globalize.translate('MenuClose')}
                aria-expanded
                className='navPanelToggle'
                onClick={onClose}
            >
                <MenuIcon />
            </IconButton>
        </Tooltip>
        <ServerButton />
    </Toolbar>
);

export default DockedDrawerHeader;
