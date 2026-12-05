// OdsMediaPlayer's view helpers (Odyssey Design System · components/MediaPlayer). The player owns no media element:
// this module only binds the seek slider's keys and reports the drawn line's width, which decides whether chapters
// can be drawn as segments (OdsMediaPlayback.Segmented).
//
// The seek keys are podcast-player.js's bindSeek (one copy of the key map: ←/→ 5 s, PageUp/PageDown 60 s, Home/End,
// modified keys left to the browser). Importing that module starts nothing: its <audio> is created only by start().
export { bindSeek, unbindSeek } from './podcast-player.js';

const observers = new WeakMap();

// Reports the element's width (whole pixels) to owner.OnLineWidth now and on every change.
export function observeWidth(el, owner) {
    if (!el || !owner || observers.has(el)) {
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
        observers.set(el, null);
        return;
    }
    const ro = new ResizeObserver(report);
    ro.observe(el);
    observers.set(el, ro);
}

export function unobserveWidth(el) {
    const ro = el && observers.get(el);
    if (ro) {
        ro.disconnect();
    }
    if (el) {
        observers.delete(el);
    }
}
