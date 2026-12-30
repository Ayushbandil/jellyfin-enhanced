/**
 * Decides what the gallery can show, and collects it from folders, playlists and collections.
 * @module components/slideshow/galleryItems
 */

const ITEM_TYPES = [ 'Photo', 'Video' ];
const FOLDER_TYPES = [ 'Folder', 'PhotoAlbum' ];
/** These have an order of their own. */
const LIST_TYPES = [ 'Playlist', 'BoxSet' ];

/** Longer lists do not fit in a URL. */
const MAX_IDS_IN_URL = 100;

/** Whether an item is a photo or a home video. Films and episodes are not. */
export const isGalleryItem = item => ITEM_TYPES.includes(item.Type);

const isGalleryFolder = item => FOLDER_TYPES.includes(item.Type) || item.CollectionType === 'homevideos';

/** Whether an item can contain photos and home videos. It can still have something else in it. */
export const canContainGalleryItems = item => isGalleryFolder(item) || LIST_TYPES.includes(item.Type);

const toArray = value => (Array.isArray(value) ? value : value?.split(',') ?? []);

const compareNames = (a, b) => a.localeCompare(b, undefined, { numeric: true, sensitivity: 'base' });

/**
 * Orders the files of a folder and its subfolders like the pages do that show them: a subfolder has one place in the list.
 * Files that are next to each other keep their order.
 */
function sortLikePages(items, foldersFirst, isDescending) {
    const entries = items.map((item, index) => ({
        item,
        index,
        isWaiting: !!item.UnsyncedUploader,
        path: (item.Path || '').split(/[\\/]/)
    }));

    const compare = (a, b) => {
        // Uploads that are not in the library yet are on top of every page
        if (a.isWaiting !== b.isWaiting) return a.isWaiting ? -1 : 1;
        if (a.isWaiting) return a.index - b.index;

        const depth = Math.min(a.path.length, b.path.length) - 1;
        let i = 0;
        while (i < depth && a.path[i] === b.path[i]) i++;

        const isFolderA = i < a.path.length - 1;
        const isFolderB = i < b.path.length - 1;
        if (!isFolderA && !isFolderB) return a.index - b.index;

        const order = foldersFirst && isFolderA !== isFolderB ?
            Number(isFolderB) - Number(isFolderA) :
            compareNames(a.path[i], b.path[i]);
        return (isDescending ? -order : order) || a.index - b.index;
    };

    return entries.sort(compare).map(({ item }) => item);
}

async function loadFolder(apiClient, folder, { SortBy, SortOrder } = {}, shuffle = false) {
    const userId = apiClient.getCurrentUserId();
    const isList = LIST_TYPES.includes(folder.Type);
    const query = {
        ParentId: folder.Id,
        Recursive: folder.Type !== 'Playlist',
        Filters: 'IsNotFolder',
        ExcludeLocationTypes: 'Virtual',
        CollapseBoxSetItems: false,
        EnableTotalRecordCount: false,
        Fields: 'Path'
    };

    // Most lists and many folders have something else, which one item already tells
    const probe = await apiClient.getItems(userId, { ...query, Limit: 1 });
    if (!probe.Items.length || !isGalleryItem(probe.Items[0])) return null;

    const sortBy = toArray(SortBy).filter(value => value !== 'Unsynced');
    if (!sortBy.length) sortBy.push('SortName');
    const isDescending = toArray(SortOrder)[0] === 'Descending';
    const isByName = [ 'IsFolder', 'SortName' ].includes(sortBy[0]);

    if (shuffle) {
        query.SortBy = 'Random';
    } else if (!isList) {
        query.SortBy = [ 'Unsynced', ...sortBy.filter(value => value !== 'IsFolder') ].join(',');
        query.SortOrder = isDescending ? 'Descending' : 'Ascending';
    }

    const { Items: items } = await apiClient.getItems(userId, query);
    if (!items.every(isGalleryItem)) return null;

    return shuffle || isList || !isByName ?
        items :
        sortLikePages(items, sortBy[0] === 'IsFolder', isDescending);
}

function shuffleItems(items) {
    for (let i = items.length - 1; i > 0; i--) {
        const j = Math.floor(Math.random() * (i + 1));
        [ items[i], items[j] ] = [ items[j], items[i] ];
    }
    return items;
}

/**
 * Collects the photos and videos of some items. Folders include everything inside them, as when they are downloaded.
 * @param {object} apiClient The API client.
 * @param {object[]} items Photos, videos, folders, playlists or collections.
 * @param {object} [sort] SortBy and SortOrder of the page that shows the contents.
 * @param {boolean} [shuffle] Whether the order is random.
 * @returns {Promise<object[]|null>} The photos and videos, or null if there is anything else, such as films.
 */
export async function collectGalleryItems(apiClient, items, sort, shuffle) {
    if (!items.length || !items.every(item => isGalleryItem(item) || canContainGalleryItems(item))) return null;

    const result = new Map();
    for (const item of items) {
        const contents = isGalleryItem(item) ? [ item ] : await loadFolder(apiClient, item, sort, shuffle);
        if (!contents && items.length === 1) return null;
        for (const content of contents ?? []) result.set(content.Id, content);
    }

    const contents = Array.from(result.values());
    if (!contents.length) return null;
    return shuffle && items.length > 1 ? shuffleItems(contents) : contents;
}

/**
 * Loads items in the order of their ids.
 * @param {object} apiClient The API client.
 * @param {string[]} ids The ids.
 * @returns {Promise<object[]>} The items that still exist.
 */
export async function loadItemsInOrder(apiClient, ids) {
    const requests = [];
    for (let i = 0; i < ids.length; i += MAX_IDS_IN_URL) {
        requests.push(apiClient.getItems(apiClient.getCurrentUserId(), {
            Ids: ids.slice(i, i + MAX_IDS_IN_URL).join(','),
            Fields: 'Path'
        }));
    }

    const items = new Map((await Promise.all(requests)).flatMap(({ Items }) => Items).map(item => [ item.Id, item ]));
    return ids.map(id => items.get(id)).filter(item => !!item);
}
