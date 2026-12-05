// OdsMediaPlayer's view helpers (Odyssey Design System · components/MediaPlayer). The player owns no media element:
// this module only binds the seek slider's keys and reports the drawn line's width, which decides whether chapters
// can be drawn as segments (OdsMediaPlayback.Segmented).
//
// The seek keys are podcast-player.js's bindSeek (one copy of the key map: ←/→ 5 s, PageUp/PageDown 60 s, Home/End,
// modified keys left to the browser). Importing that module starts nothing: its <audio> is created only by start().
export { bindSeek, unbindSeek } from './podcast-player.js';

// Observers by the player's key, not by element: when a layout change replaces the line, the old element is already
// out of the DOM and an ElementReference to it arrives here as null, so only the key can find its observer.
const observers = new Map();

// Reports the element's width (whole pixels) to owner.OnLineWidth now and on every change. A second call for the
// same key replaces the first.
export function observeWidth(key, el, owner) {
    unobserveWidth(key);
    if (!el || !owner) {
        return;
    }
    let last = -1;
    const report = () => {
        const w = Math.round(el.getBoundingClientRect().width);
        if (w !== last) {
            last = w;
            owner.invokeMethodAsync('OnLineWidth', w).catch(() => {});
        }
    };
    report();
    if (typeof ResizeObserver === 'undefined') {
        return;
    }
    const ro = new ResizeObserver(report);
    ro.observe(el);
    observers.set(key, ro);
}

export function unobserveWidth(key) {
    const ro = observers.get(key);
    if (ro) {
        ro.disconnect();
        observers.delete(key);
    }
}
