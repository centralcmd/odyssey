// The dashboard Feed card: after ✓ or Mark all read removes the focused control, focus moves to the first of the
// given ids that is still on the page (the next row's ✓, the previous row's, then the card heading), so it never
// falls to <body> (WCAG 2.4.3).
export function focusFirst(ids) {
    for (const id of ids) {
        const el = document.getElementById(id);
        if (el && typeof el.focus === 'function') {
            try { el.focus(); } catch { /* removed meanwhile; try the next */ }
            return;
        }
    }
}
