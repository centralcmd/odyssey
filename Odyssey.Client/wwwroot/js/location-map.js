// The location map's interop seam (issue #371 §4): the ONE place that touches MapLibre. OdsLocationMap.razor
// drives it through create / update / setStyle / dispose and hears back through [JSInvokable] callbacks,
// each carrying the generation it was created under so a late callback from a disposed map is ignored.
//
// MapLibre is vendored (wwwroot/lib/maplibre-gl, see its README) and loaded on the first map only, never
// at app start. Every node built here uses createElement + textContent: no HTML string ever reaches the
// DOM, and the style's own attribution never renders (attributionControl: false — the configured caption
// is Blazor's, under the frame).

const LIB_DIR = new URL('../lib/maplibre-gl/', import.meta.url);
const PMTILES_SCRIPT = new URL('../lib/pmtiles/pmtiles.js', import.meta.url);
const STYLESHEETS = [new URL('maplibre-gl.css', LIB_DIR), new URL('../css/location-map.css', import.meta.url)];

// The app's own English strings (§6.10, X11). MapLibre's built-in table is replaced through `locale`.
const LOCALE = {
    'Map.Title': '',
    'Marker.Title': '',
    'Popup.Close': 'Close',
    'NavigationControl.ZoomIn': 'Zoom in',
    'NavigationControl.ZoomOut': 'Zoom out',
    'CooperativeGesturesHandler.WindowsHelpText': 'Use Ctrl + scroll to zoom the map',
    'CooperativeGesturesHandler.MacHelpText': 'Use ⌘ + scroll to zoom the map',
    'CooperativeGesturesHandler.MobileHelpText': 'Use two fingers to move the map',
};

// The pan pad. The centre button's label is per map (#659): "Re-centre on pin", or the consumer's wording for the
// point and its secondary pins, swapped in place by setMarkers.
const CONTROLS = [
    { key: 'n', label: 'Pan north', glyph: 'keyboard_arrow_up' },
    { key: 'w', label: 'Pan west', glyph: 'keyboard_arrow_left' },
    { key: 'c', label: null, glyph: 'my_location' },
    { key: 'e', label: 'Pan east', glyph: 'keyboard_arrow_right' },
    { key: 's', label: 'Pan south', glyph: 'keyboard_arrow_down' },
];

const LOAD_TIMEOUT_MS = 15000;
const TILE_ERRORS_BEFORE_LOAD = 3;
const DEGRADED_ERRORS = 5;
const DEGRADED_WINDOW_MS = 10000;
const DEGRADED_CLEAR_MS = 30000;
const CONTEXT_RESTORE_MS = 3000;
// Secondary pins (#659 §8): at most four (one per weather measure group), each within a degree of the main pin, or none.
const MAX_MARKERS = 4;
const MARKER_REACH_DEG = 1;
const FIT_PADDING_PX = 56;
const POPUP_GAP_PX = 8;

let libPromise = null;
let nextId = 0;
// Live maps by handle. .NET holds only the integer, so nothing on its side can outlive a map's teardown.
const live = new Map();

/** WebGL 2 or 1 context probe. Creates no map. */
export function isSupported() {
    try {
        const canvas = document.createElement('canvas');
        return !!(canvas.getContext('webgl2') || canvas.getContext('webgl'));
    } catch {
        return false;
    }
}

function loadStylesheet(href) {
    const existing = document.querySelector(`link[data-location-map="${href}"]`);
    if (existing) return Promise.resolve();
    return new Promise(resolve => {
        const link = document.createElement('link');
        link.rel = 'stylesheet';
        link.href = href;
        link.dataset.locationMap = href;
        // A stylesheet that fails still lets the map render; its controls are then unstyled, not absent.
        link.addEventListener('load', () => resolve(), { once: true });
        link.addEventListener('error', () => resolve(), { once: true });
        document.head.appendChild(link);
    });
}

// pmtiles@4.5.0's ESM build imports the bare specifier "fflate", which a browser cannot resolve without an
// import map the CSP forbids, so the self-contained classic build is loaded instead: a <script src> from
// 'self', which defines the global `pmtiles` (lib/pmtiles/README.md).
function loadClassicScript(href) {
    if (globalThis.pmtiles) return Promise.resolve();
    return new Promise((resolve, reject) => {
        const script = document.createElement('script');
        script.src = href;
        script.async = true;
        script.addEventListener('load', () => resolve(), { once: true });
        script.addEventListener('error', () => { script.remove(); reject(new Error('pmtiles failed to load')); }, { once: true });
        document.head.appendChild(script);
    });
}

// The self-hosted basemap (issue #384): one PMTiles archive the client container serves at exactly
// /basemap/basemap.pmtiles, behind nginx's auth_request. It is registered under that URL before any style can
// name it, so the library never builds a default source of its own for it. Registered once per page.
//
// 'same-origin' sends the session cookie, and only to the deployment: the file is authorized by
// auth_request (#384 §7.2), the one deliberate exception to "map requests carry no cookie". Styles, glyphs
// and the sprite still go out without one (transformRequest in build()).
function registerBasemapProtocol(lib) {
    const protocol = new pmtiles.Protocol();
    protocol.add(new pmtiles.PMTiles(new pmtiles.FetchSource('/basemap/basemap.pmtiles', new Headers(), 'same-origin')));
    lib.addProtocol('pmtiles', protocol.tile);
}

function loadLibrary() {
    libPromise ??= (async () => {
        await Promise.all(STYLESHEETS.map(u => loadStylesheet(u.href)));
        const [lib] = await Promise.all([import(new URL('maplibre-gl.js', LIB_DIR).href), loadClassicScript(PMTILES_SCRIPT.href)]);
        // Same-origin, so MapLibre starts it as `new Worker(url, { type: 'module' })`: worker-src 'self'
        // is enough and no blob: worker is ever created (#370 §7.7).
        lib.setWorkerUrl(new URL('maplibre-gl-worker.js', LIB_DIR).href);
        registerBasemapProtocol(lib);
        return lib;
    })();
    // A failed load is not cached: Try again re-imports.
    libPromise.catch(() => { libPromise = null; });
    return libPromise;
}

// MapLibre 6 refuses a root-relative sprite URL ("must be absolute"), which the self-hosted styles (issue #384)
// use so they name no host. Resolve a root-relative sprite and glyphs URL against the page's own origin when a
// style loads: still same-origin, and a remote style's absolute URLs pass through untouched.
function sameOriginStyle(_previous, next) {
    // Joined, not new URL(): that would percent-encode the {fontstack} and {range} tokens MapLibre fills in.
    const absolute = url => (typeof url === 'string' && url.startsWith('/') && !url.startsWith('//')) ? location.origin + url : url;
    // Only keys the style has: an added `glyphs: undefined` fails MapLibre's validation.
    const style = { ...next };
    if (typeof next.glyphs === 'string') style.glyphs = absolute(next.glyphs);
    if (typeof next.sprite === 'string') style.sprite = absolute(next.sprite);
    else if (Array.isArray(next.sprite)) style.sprite = next.sprite.map(entry => ({ ...entry, url: absolute(entry.url) }));
    return style;
}

const reducedMotion = () => window.matchMedia?.('(prefers-reduced-motion: reduce)').matches === true;

function node(tag, attrs = {}, text) {
    const el = document.createElement(tag);
    for (const [k, v] of Object.entries(attrs)) {
        if (v !== null && v !== undefined) el.setAttribute(k, v);
    }
    if (text !== undefined) el.textContent = text;
    return el;
}

function glyph(name) {
    return node('span', { class: 'material-icons', 'aria-hidden': 'true' }, name);
}

const usable = (lat, lng) => Number.isFinite(lat) && Number.isFinite(lng) && Math.abs(lat) <= 90 && Math.abs(lng) <= 180;

/**
 * The secondary pins worth drawing. Interop input is not trusted, so this re-checks what .NET already checked: a
 * usable position, the first of each id, at most four, plain strings only — and none at all when one lies beyond a
 * degree of the main pin. Never throws.
 */
export function validMarkers(list, lat, lng) {
    if (!Array.isArray(list) || !usable(lat, lng)) return [];
    const seen = new Set();
    const out = [];
    for (const m of list) {
        if (out.length >= MAX_MARKERS) break;
        if (!m || typeof m.id !== 'string' || seen.has(m.id) || !usable(m.lat, m.lng)) continue;
        seen.add(m.id);
        out.push({
            id: m.id,
            lat: m.lat,
            lng: m.lng,
            pinName: String(m.pinName ?? ''),
            heading: String(m.heading ?? ''),
            lines: Array.isArray(m.lines) ? m.lines.map(l => String(l ?? '')) : [],
        });
    }
    return out.some(m => Math.abs(m.lat - lat) > MARKER_REACH_DEG || Math.abs(m.lng - lng) > MARKER_REACH_DEG) ? [] : out;
}

/**
 * Builds the map. Resolves to an integer handle, or rejects when MapLibre cannot be loaded. Every later outcome
 * (ready, failure, degraded, context loss) arrives through `dotnet`, tagged with `generation`.
 */
export async function create(element, options, dotnet, generation) {
    const lib = await loadLibrary();
    const handle = ++nextId;
    const h = { handle, disposed: false, timers: {}, listeners: [] };
    // Registered first, so a build that throws part-way is torn down by dispose like any other map.
    live.set(handle, h);
    try {
        build(lib, h, element, options, dotnet, generation);
    } catch (e) {
        dispose(handle);
        // The Map constructor throws only when the GPU context cannot be created: the browser can't draw
        // maps, the webgl-unavailable state, not a tile failure. 0 tells .NET exactly that.
        if (!h.map) return 0;
        throw e;
    }
    return handle;
}

function build(lib, h, element, options, dotnet, generation) {
    const id = `loc-map-${h.handle}`;
    Object.assign(h, {
        id, lib, generation, dotnet, ready: false, failed: false,
        lngLat: [options.lng, options.lat], name: options.name,
        tileErrors: [], degraded: false,
    });

    const call = (method, ...args) => {
        if (h.disposed) return;
        dotnet.invokeMethodAsync(method, h.generation, ...args).catch(() => { });
    };
    const fail = kind => {
        if (h.failed || h.disposed) return;
        h.failed = true;
        clearTimeout(h.timers.load);
        call('OnFailed', kind);
    };

    const motion = reducedMotion();
    // No style in the constructor: it cannot take a transformStyle, so the style is set right after (below).
    const map = new lib.Map({
        container: element,
        center: h.lngLat,
        zoom: options.zoom,
        maxZoom: options.maxZoom,
        attributionControl: false,
        cooperativeGestures: true,
        locale: LOCALE,
        dragRotate: false,
        pitchWithRotate: false,
        touchPitch: false,
        fadeDuration: motion ? 0 : 300,
        // Tiles, glyphs, sprites and styles go out with no cookie, same-origin styles included (§5).
        transformRequest: url => ({ url, credentials: 'omit' }),
    });
    h.map = map;
    map.setStyle(options.styleUrl, { transformStyle: sameOriginStyle });
    map.keyboard.disableRotation();
    map.touchZoomRotate.disableRotation();
    if (motion) map.dragPan.enable({ maxSpeed: 0 });

    // The surface: exactly one map element (§6.2). MapLibre's own role and label are replaced.
    const canvas = map.getCanvas();
    canvas.setAttribute('role', 'group');
    canvas.setAttribute('aria-roledescription', 'map');
    canvas.setAttribute('aria-label', options.name);
    if (options.describedBy) canvas.setAttribute('aria-describedby', options.describedBy);
    map.getContainer().removeAttribute('aria-label');

    // Every pin is a real <button> controlling its own non-modal popup (§6.4). The main pin is "{Name} pin"; the
    // secondary pins (#659) are the consumer's, after it in DOM and so in Tab order. One popup is open at a time.
    h.motion = motion;
    h.startZoom = options.zoom;
    h.secondary = [];
    h.main = buildPin(lib, h, { id: 'main', lngLat: h.lngLat, pinName: `${options.name} pin`, heading: options.name, lines: [] }, `${id}-popup`, true);
    // A click on the map closes whichever popup is open; focus stays wherever that click put it (§6.4).
    map.on('click', e => {
        const target = e.originalEvent?.target;
        if (target instanceof Element && target.closest('.loc-map-pin, .loc-map-popup')) return;
        for (const m of allPins(h)) m.close(false, false);
    });

    buildControls(h, map, motion, options.recentreLabel || 'Re-centre on pin');
    placeSecondary(lib, h, validMarkers(options.markers, options.lat, options.lng));
    // The first view fits the point and its secondary pins, never closer than the start zoom; no animation.
    if (h.secondary.length) fit(h, 0);

    // Failure and degradation (§3).
    h.timers.load = setTimeout(() => fail('timeout'), LOAD_TIMEOUT_MS);
    map.on('load', () => {
        if (h.disposed || h.failed) return;
        h.ready = true;
        clearTimeout(h.timers.load);
        call('OnReady');
    });
    map.on('error', e => {
        if (h.disposed) return;
        // A source-level error (a sourceId, no tile) means the source's own index could not load — a TileJSON
        // or, for the self-hosted basemap, the archive's header (a 401 after sign-out, a 429, a 404). Such a
        // source draws nothing at all, and MapLibre still fires 'load' after it, so counting it as one tile
        // error would leave a blank map reporting ready (issue #384 review). Fail at once, before or after ready.
        if (e.sourceId && !e.tile) { fail('tiles'); return; }
        const isTile = !!(e.tile || e.sourceId);
        if (!h.ready) {
            if (!isTile) { fail('style'); return; }
            h.tileErrors.push(Date.now());
            if (h.tileErrors.length >= TILE_ERRORS_BEFORE_LOAD) fail('tiles');
            return;
        }
        if (!isTile) {
            // After ready, a non-tile error is a style swap that failed.
            if (h.styleSwapping) fail('style');
            return;
        }
        const now = Date.now();
        h.tileErrors = h.tileErrors.filter(t => now - t < DEGRADED_WINDOW_MS);
        h.tileErrors.push(now);
        if (!h.degraded && h.tileErrors.length >= DEGRADED_ERRORS) {
            h.degraded = true;
            call('OnDegraded');
        }
        if (h.degraded) {
            clearTimeout(h.timers.degraded);
            h.timers.degraded = setTimeout(() => {
                h.degraded = false;
                h.tileErrors = [];
                call('OnRecovered');
            }, DEGRADED_CLEAR_MS);
        }
    });
    map.on('style.load', () => { h.styleSwapping = false; });

    on(h, canvas, 'webglcontextlost', () => {
        clearTimeout(h.timers.context);
        h.timers.context = setTimeout(() => call('OnContextLost'), CONTEXT_RESTORE_MS);
    });
    on(h, canvas, 'webglcontextrestored', () => {
        if (!h.timers.context) return;
        clearTimeout(h.timers.context);
        h.timers.context = null;
        call('OnContextRestored');
    });

    // The frame's width follows the card; MapLibre does not watch it on its own (§4, F2).
    if (typeof ResizeObserver !== 'undefined') {
        h.resizeObserver = new ResizeObserver(() => { if (!h.disposed) map.resize(); });
        h.resizeObserver.observe(element);
    }
}

const allPins = h => [h.main, ...h.secondary];

/**
 * One pin and its popup. Built only from node(): every string lands as textContent or an attribute, so a station or
 * place name can never become markup. A secondary pin's strings sit in <bdi>, so a right-to-left run or an override
 * character cannot reorder the text around it.
 */
function buildPin(lib, h, spec, popupId, main) {
    const map = h.map;
    const headingId = `${popupId}-h`;
    const pin = node('button', { type: 'button', class: main ? 'loc-map-pin' : 'loc-map-pin secondary', 'aria-label': spec.pinName, 'aria-expanded': 'false', 'aria-controls': popupId });
    if (main) {
        pin.appendChild(node('span', { class: 'loc-map-pin-shape', 'aria-hidden': 'true' }));
    } else {
        const shape = node('span', { class: 'loc-map-pin-station', 'aria-hidden': 'true' });
        shape.appendChild(glyph('sensors'));
        pin.appendChild(shape);
    }
    // The main pin's tip is its coordinate; a secondary pin is centred on its own.
    const marker = new lib.Marker({ element: pin, anchor: main ? 'bottom' : 'center' }).setLngLat(spec.lngLat).addTo(map);

    const content = node('div', { id: popupId, class: main ? 'loc-map-popup' : 'loc-map-popup secondary', role: 'dialog', 'aria-labelledby': headingId });
    const heading = node('h3', { id: headingId });
    if (main) {
        heading.textContent = spec.heading;
        content.appendChild(heading);
    } else {
        heading.appendChild(node('bdi', {}, spec.heading));
        const body = node('div', { class: 'loc-map-popup-body' });
        body.appendChild(heading);
        for (const line of spec.lines) {
            const p = node('p', { class: 'loc-map-popup-line' });
            p.appendChild(node('bdi', {}, line));
            body.appendChild(p);
        }
        content.appendChild(body);
    }
    const close = node('button', { type: 'button', class: 'loc-map-popup-close', 'aria-label': 'Close' });
    close.appendChild(glyph('close'));
    content.appendChild(close);
    const popup = new lib.Popup({ closeButton: false, closeOnClick: false, closeOnMove: false, focusAfterOpen: false, maxWidth: 'none', className: 'loc-map-popup-host' })
        .setDOMContent(content);

    const m = { id: spec.id, lngLat: spec.lngLat, pin, marker, popup, content, heading, listeners: [] };
    const listen = (target, type, fn) => {
        target.addEventListener(type, fn);
        m.listeners.push(() => target.removeEventListener(type, fn));
    };
    m.open = () => {
        // One popup at a time: the others close first WITHOUT moving focus, then focus goes to this one's Close.
        for (const other of allPins(h)) if (other !== m) other.close(false, false);
        const frameHeight = map.getContainer().clientHeight;
        const below = map.project(m.lngLat).y <= frameHeight / 2;
        const reach = main ? pin.offsetHeight : pin.offsetHeight / 2;
        const offset = below ? [0, main ? POPUP_GAP_PX : reach + POPUP_GAP_PX] : [0, -(reach + POPUP_GAP_PX)];
        popup.options.anchor = below ? 'top' : 'bottom';
        popup.setOffset(offset).setLngLat(m.lngLat).addTo(map);
        pin.setAttribute('aria-expanded', 'true');
        close.focus();
    };
    // returnFocus: put focus on this pin. keepIfInside: also when focus was in this popup or on its pin.
    m.close = (returnFocus, keepIfInside = true) => {
        if (!popup.isOpen()) return;
        const focusWasInside = content.contains(document.activeElement) || document.activeElement === pin;
        popup.remove();
        pin.setAttribute('aria-expanded', 'false');
        if (returnFocus || (keepIfInside && focusWasInside)) pin.focus();
    };
    listen(pin, 'click', () => (popup.isOpen() ? m.close(true) : m.open()));
    listen(pin, 'keydown', e => { if (e.key === 'Escape' && popup.isOpen()) { e.preventDefault(); m.close(true); } });
    listen(close, 'click', () => m.close(true));
    listen(content, 'keydown', e => { if (e.key === 'Escape') { e.preventDefault(); e.stopPropagation(); m.close(true); } });
    m.remove = () => {
        for (const off of m.listeners) off();
        try { popup.remove(); } catch { /* already gone */ }
        try { marker.remove(); } catch { /* already gone */ }
    };
    return m;
}

/** Replaces the secondary pins. Appended after the main pin, so they follow it in DOM and Tab order. */
function placeSecondary(lib, h, markers) {
    for (const m of h.secondary) m.remove();
    h.secondary = markers.map((spec, n) => buildPin(lib, h,
        { id: spec.id, lngLat: [spec.lng, spec.lat], pinName: spec.pinName, heading: spec.heading, lines: spec.lines },
        `${h.id}-m${n}-popup`, false));
}

/** The fitted view: the main pin and every secondary pin, never closer than the start zoom. */
function fit(h, duration) {
    const bounds = allPins(h).reduce((b, m) => b.extend(m.lngLat), new h.lib.LngLatBounds(h.lngLat, h.lngLat));
    h.map.fitBounds(bounds, { padding: FIT_PADDING_PX, maxZoom: h.startZoom, duration });
}

function buildControls(h, map, motion, recentreLabel) {
    const container = map.getContainer();
    const dpad = node('div', { class: 'loc-map-dpad' });
    const third = axis => Math.round((axis === 'x' ? container.clientWidth : container.clientHeight) / 3);
    const actions = {
        n: () => map.panBy([0, -third('y')], { duration: 0 }),
        s: () => map.panBy([0, third('y')], { duration: 0 }),
        w: () => map.panBy([-third('x'), 0], { duration: 0 }),
        e: () => map.panBy([third('x'), 0], { duration: 0 }),
        // Re-centre: on the point alone, or on the current fitted view of the point and its secondary pins.
        c: () => (h.secondary.length ? fit(h, motion ? 0 : 200) : map.jumpTo({ center: h.lngLat })),
    };
    for (const c of CONTROLS) {
        const b = node('button', { type: 'button', class: `loc-map-btn ${c.key}`, 'aria-label': c.label ?? recentreLabel });
        b.appendChild(glyph(c.glyph));
        on(h, b, 'click', actions[c.key]);
        dpad.appendChild(b);
        if (c.key === 'c') h.recentre = b;
    }

    const zoom = node('div', { class: 'loc-map-zoom' });
    const zoomIn = node('button', { type: 'button', class: 'loc-map-btn', 'aria-label': 'Zoom in' });
    zoomIn.appendChild(glyph('add'));
    const zoomOut = node('button', { type: 'button', class: 'loc-map-btn', 'aria-label': 'Zoom out' });
    zoomOut.appendChild(glyph('remove'));
    // Steps accumulate onto the zoom being eased TO, so a second click mid-animation is not lost.
    let target = null;
    const current = () => target ?? map.getZoom();
    // aria-disabled, never disabled: a control at its limit keeps focus and does nothing (§6.3).
    const atMax = () => current() >= map.getMaxZoom() - 1e-6;
    const atMin = () => current() <= map.getMinZoom() + 1e-6;
    const mark = (button, limit) => (limit ? button.setAttribute('aria-disabled', 'true') : button.removeAttribute('aria-disabled'));
    const sync = () => {
        mark(zoomIn, atMax());
        mark(zoomOut, atMin());
        // The settled zoom, readable from outside: the E2E tier asserts the start zoom and the cap with it.
        container.dataset.zoom = map.getZoom().toFixed(2);
    };
    const step = delta => {
        target = Math.max(map.getMinZoom(), Math.min(map.getMaxZoom(), Math.round(current()) + delta));
        map.easeTo({ zoom: target, duration: motion ? 0 : 200 });
        sync();
    };
    on(h, zoomIn, 'click', () => { if (!atMax()) step(1); });
    on(h, zoomOut, 'click', () => { if (!atMin()) step(-1); });
    map.on('zoom', () => { if (target === null) sync(); });
    map.on('zoomend', () => { target = null; sync(); });
    sync();
    zoom.append(zoomIn, zoomOut);

    container.append(dpad, zoom);
}

function on(h, target, type, fn) {
    target.addEventListener(type, fn);
    h.listeners.push(() => target.removeEventListener(type, fn));
}

/** Moves the pin (keeping the zoom) and renames the pin, popup and map. */
export function update(handle, values) {
    const h = live.get(handle);
    if (!h) return;
    const moved = values.lat !== h.lngLat[1] || values.lng !== h.lngLat[0];
    if (moved) {
        h.lngLat = [values.lng, values.lat];
        h.main.lngLat = h.lngLat;
        h.main.marker.setLngLat(h.lngLat);
        if (h.main.popup.isOpen()) h.main.popup.setLngLat(h.lngLat);
        h.map.jumpTo({ center: h.lngLat });
    }
    if (values.name !== h.name) {
        h.name = values.name;
        h.main.pin.setAttribute('aria-label', `${values.name} pin`);
        h.main.heading.textContent = values.name;
        h.map.getCanvas().setAttribute('aria-label', values.name);
    }
}

/**
 * Replaces the secondary pins (#659 §3.1 step 9). .NET calls this only when the set changed by value. The view
 * re-fits only when `refit` (the set went from empty to non-empty); otherwise the viewer's pan and zoom are kept
 * and Re-centre targets the new set. The Re-centre label is swapped in place.
 */
export function setMarkers(handle, markers, refit, recentreLabel) {
    const h = live.get(handle);
    if (!h) return;
    const focused = h.secondary.some(m => m.pin === document.activeElement || m.content.contains(document.activeElement));
    placeSecondary(h.lib, h, validMarkers(markers, h.lngLat[1], h.lngLat[0]));
    if (typeof recentreLabel === 'string' && h.recentre) h.recentre.setAttribute('aria-label', recentreLabel);
    // A removed pin held focus: keep it in the map rather than letting it fall to <body>.
    if (focused) h.map.getCanvas().focus();
    if (refit && h.secondary.length) fit(h, h.motion ? 0 : 200);
}

/** Focus the map surface (its canvas) — where Try again lands once the map is ready (§6.12). */
export function focusSurface(handle) {
    const h = live.get(handle);
    if (!h) return;
    h.map.getCanvas().focus();
}

/** Whether keyboard focus is anywhere inside this map — so a silent re-create can put it back. */
export function hasFocus(handle) {
    const h = live.get(handle);
    return !!h && h.map.getContainer().contains(document.activeElement);
}

/** The theme swap. The markers and popups are DOM and survive it. */
export function setStyle(handle, styleUrl) {
    const h = live.get(handle);
    if (!h) return;
    h.styleSwapping = true;
    h.map.setStyle(styleUrl, { transformStyle: sameOriginStyle });
}

/** Idempotent; safe on a handle whose map never loaded. */
export function dispose(handle) {
    const h = live.get(handle);
    if (!h) return;
    live.delete(handle);
    h.disposed = true;
    for (const t of Object.values(h.timers)) clearTimeout(t);
    h.resizeObserver?.disconnect();
    for (const off of h.listeners) off();
    for (const m of h.main ? allPins(h) : []) m.remove();
    try { h.map?.remove(); } catch { /* already gone */ }
}
