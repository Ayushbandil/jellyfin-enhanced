import classNames from 'classnames';
import React, { type FC, type PropsWithChildren, useCallback } from 'react';
import { createPortal } from 'react-dom';

import { appRouter } from 'components/router/appRouter';
import globalize from 'lib/globalize';

import './memories.scss';

interface GameScreenProps {
    className?: string
    /** The number of this question, starting with 0. */
    number?: number
    count?: number
    /** The address of the photo, for the soft background. */
    background?: string
    /** A button at the top. */
    action?: React.ReactNode
}

/** The whole screen for the game, over the header and the menu. */
const GameScreen: FC<PropsWithChildren<GameScreenProps>> = ({ className, number, count = 0, background, action, children }) => {
    const onClose = useCallback(() => {
        void appRouter.back();
    }, []);

    return createPortal(
        <div className={classNames('memoryGame', className)}>
            <div className='memoryGameBackground'>
                {background && <img src={background} alt='' />}
            </div>
            {children}
            <div className='memoryGameTop'>
                {number !== undefined && (
                    <div className='memoryGameSteps' aria-hidden='true'>
                        {Array.from({ length: count }, (_, step) => <i key={step} className={classNames({ done: step <= number })} />)}
                    </div>
                )}
                <div className='memoryGameBar'>
                    <button type='button' className='memoryGameClose' title={globalize.translate('ButtonClose')} aria-label={globalize.translate('ButtonClose')} onClick={onClose}>
                        <span className='material-icons close' aria-hidden='true' />
                    </button>
                    {number !== undefined && <span className='memoryGameNumber'>{globalize.translate('MemoryGameNumber', number + 1, count)}</span>}
                    {action}
                </div>
            </div>
        </div>,
        document.body
    );
};

export default GameScreen;
