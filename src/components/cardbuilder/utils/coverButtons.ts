import type { CardOptions } from 'types/cardOptions';

interface CoverItem {
    Id?: string | null;
    IsPlaceHolder?: boolean | null;
    LocationType?: string | null;
    MediaType?: string | null;
    Type?: string | null;
}

/** A tap on the cover of these already plays them or shows what is in them. */
const TYPES_WITHOUT_PLAY = [ 'CollectionFolder', 'Folder', 'Person', 'Photo', 'PhotoAlbum', 'UserView', 'Video' ];

/**
 * Tells which buttons a cover has where there is no mouse.
 * Every cover has a menu, so that everything can be done from every page.
 */
export function getCoverButtons(item: CoverItem, options: CardOptions) {
    let play = options.overlayPlayButton;
    if (play == null && !options.overlayMoreButton && !options.overlayInfoButton && !options.cardLayout) {
        play = item.MediaType === 'Video';
    }

    return {
        play: !!play
            && !item.IsPlaceHolder
            && (item.LocationType !== 'Virtual' || !item.MediaType || item.Type === 'Program')
            && !TYPES_WITHOUT_PLAY.includes(item.Type || ''),
        // Cards with a footer have the button there
        more: !!options.overlayMoreButton || (!!item.Id && !options.cardLayout && !options.disableHoverMenu)
    };
}
