import React, { type FC } from 'react';
import ButtonGroup from '@mui/material/ButtonGroup';
import classNames from 'classnames';

import { appRouter } from 'components/router/appRouter';
import { ItemAction } from 'constants/itemAction';
import type { ItemDto } from 'types/base/models/item-dto';
import type { CardOptions } from 'types/cardOptions';

import { getCoverButtons } from '../utils/coverButtons';
import PlayArrowIconButton from '../../common/PlayArrowIconButton';
import MoreVertIconButton from '../../common/MoreVertIconButton';

interface CardOverlayButtonsProps {
    action: ItemAction;
    item: ItemDto;
    cardOptions: CardOptions;
}

const CardOverlayButtons: FC<CardOverlayButtonsProps> = ({
    action,
    item,
    cardOptions
}) => {
    const { play, more } = getCoverButtons(item, cardOptions);

    const url = appRouter.getRouteUrl(item, {
        parentId: cardOptions.parentId
    });

    const btnCssClass = classNames(
        'paper-icon-button-light',
        'cardOverlayButton',
        'itemAction'
    );

    const centerPlayButtonClass = classNames(
        btnCssClass,
        'cardOverlayButton-centered'
    );

    return (
        <a
            href={url}
            aria-label={item.Name || ''}
            // This covers the image, so without the action a tap on a photo would open its details
            className='itemAction'
            data-action={action}
            style={{
                position: 'absolute',
                top: 0,
                left: 0,
                bottom: 0,
                right: 0,
                userSelect: 'none',
                borderRadius: '0.2em'
            }}
        >

            {cardOptions.centerPlayButton && (
                <PlayArrowIconButton
                    className={centerPlayButtonClass}
                    action={ItemAction.Play}
                    title='Play'
                    iconClassName='cardOverlayButtonIcon'
                />
            )}

            <ButtonGroup className='cardOverlayButton-br'>
                {play && (
                    <PlayArrowIconButton
                        className={btnCssClass}
                        action={ItemAction.Play}
                        title='Play'
                        iconClassName='cardOverlayButtonIcon'
                    />
                )}

                {more && (
                    <MoreVertIconButton
                        className={btnCssClass}
                        iconClassName='cardOverlayButtonIcon'
                    />
                )}
            </ButtonGroup>
        </a>
    );
};

export default CardOverlayButtons;
