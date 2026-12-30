import { playbackManager } from 'components/playback/playbackmanager';
import { hideCurtain, showCurtain } from 'components/slideshow/galleryCurtain';
import { allowPlayback } from 'components/slideshow/galleryVideo';

interface OpenOptions {
    itemIds: string[]
    serverId?: string | null
    /** The element with the picture that shows until the gallery is ready. */
    card: HTMLElement
    onHideItem: (item: { Id: string }) => void
}

/** Opens photos and videos in the gallery. This has to be called during a tap, see galleryVideo. */
export function openMemory({ itemIds, serverId, card, onHideItem }: OpenOptions) {
    allowPlayback();
    showCurtain(card);
    playbackManager.playInGallery({ Id: itemIds[0], ServerId: serverId }, {
        ItemIds: itemIds,
        OnHideItem: onHideItem
    }).catch(hideCurtain);
}
