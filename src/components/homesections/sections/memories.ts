import MemoriesSection from 'components/memories/MemoriesSection';
import { renderComponent } from 'utils/reactUtils';

const sections = new WeakMap<HTMLElement, () => void>();

/** Shows today's memories. The section stays empty if there are none. */
export function loadMemories(elem: HTMLElement | null) {
    if (elem) sections.set(elem, renderComponent(MemoriesSection, {}, elem));
}

export function unloadMemories(elem: HTMLElement | null) {
    if (elem) sections.get(elem)?.();
}
