// XD01-688 — framing a selected feature against the visible map area: GeoAssets.featureFraming in geoassets.js, the one pure
// planner both renderers call (plan: no move / pan / zoom, with the target centre and zoom, all zooms in Leaflet's scale) and
// measurePadding (what is open over the map — the properties panel, the tool bar, the write-rejected alert — as per-side
// padding of the map container). geoassets.js is evaluated in a node:vm context with just enough of Leaflet and the DOM to
// load (as geoassets.wms-tiles.test.mjs does). The pixel ratios are re-checked with this file's own Web Mercator helpers,
// not the production maths.
// Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.feature-framing.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const SOURCE = readFileSync(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url), 'utf8');

/** Elements a measurePadding call may look up, by selector (set per test through `withElements`). */
let registry = {};

function queryAll(selector) {
    return selector.split(',').map(s => s.trim()).flatMap(s => registry[s] ?? []);
}

/** geoassets.js loaded in a vm context; its document finds the registry's elements. */
function load() {
    const L = {
        TileLayer: { extend: () => function () { }, WMS: { prototype: { initialize() { } }, extend: () => function () { } } },
        DomEvent: { on() { } },
        Util: { bind: (fn, obj, ...args) => fn.bind(obj, ...args), emptyImageUrl: '' }
    };
    const document = {
        addEventListener() { },
        removeEventListener() { },
        createElement() { return { setAttribute() { } }; },
        querySelectorAll: queryAll,
        querySelector: selector => queryAll(selector)[0] ?? null
    };
    const window = {
        matchMedia: () => ({ matches: false, addEventListener() { }, removeEventListener() { } }),
        requestAnimationFrame: fn => setTimeout(fn, 0)
    };
    const context = { window, L, document, console, URL, setTimeout, clearTimeout, requestAnimationFrame: window.requestAnimationFrame };
    vm.createContext(context);
    vm.runInContext(SOURCE, context);
    const api = context.window.GeoAssets ?? context.GeoAssets;
    assert.ok(api && api.featureFraming, 'geoassets.js exports GeoAssets.featureFraming');
    return api.featureFraming;
}

const framing = load();
const { plan, measurePadding } = framing;

// ── Web Mercator, written for this test (Leaflet's scale: 256-px tiles) ──────────────────────────────────────────────

const worldSize = zoom => 256 * 2 ** zoom;

/** [lon, lat] → world pixels at `zoom`. */
function project([lon, lat], zoom) {
    const w = worldSize(zoom);
    const phi = lat * Math.PI / 180;
    return [(lon + 180) / 360 * w, (1 - Math.log(Math.tan(Math.PI / 4 + phi / 2)) / Math.PI) / 2 * w];
}

/** World pixels at `zoom` → [lon, lat]. */
function unproject([x, y], zoom) {
    const w = worldSize(zoom);
    const lon = x / w * 360 - 180;
    const lat = (2 * Math.atan(Math.exp(Math.PI * (1 - 2 * y / w))) - Math.PI / 2) * 180 / Math.PI;
    return [lon, lat];
}

/** Where `point` ([lon, lat]) falls in the map container (px from its top-left) for a camera at `center`/`zoom`. */
function toScreen(point, center, zoom, size) {
    const [px, py] = project(point, zoom);
    const [cx, cy] = project(center, zoom);
    return [px - cx + size.width / 2, py - cy + size.height / 2];
}

/** The [lon, lat] under container pixel (x, y) for a camera at `center`/`zoom`. */
function fromScreen([x, y], center, zoom, size) {
    const [cx, cy] = project(center, zoom);
    return unproject([cx + x - size.width / 2, cy + y - size.height / 2], zoom);
}

/** A bbox [minLon, minLat, maxLon, maxLat] whose screen box is centred at (x, y) and w × h px, for the given camera. */
function boxOnScreen({ x, y, w, h }, camera) {
    const [minLon, minLat] = fromScreen([x - w / 2, y + h / 2], camera.center, camera.zoom, camera.size);
    const [maxLon, maxLat] = fromScreen([x + w / 2, y - h / 2], camera.center, camera.zoom, camera.size);
    return [minLon, minLat, maxLon, maxLat];
}

/** The bbox's projected width and height in px at `zoom`. */
function pixelSize(bbox, zoom) {
    const [x0, y0] = project([bbox[0], bbox[3]], zoom);
    const [x1, y1] = project([bbox[2], bbox[1]], zoom);
    return [x1 - x0, y1 - y0];
}

/** The bbox's centre as the projected midpoint (what "the box centre" means on screen). */
function bboxCentre(bbox, zoom = 20) {
    const [x0, y0] = project([bbox[0], bbox[3]], zoom);
    const [x1, y1] = project([bbox[2], bbox[1]], zoom);
    return unproject([(x0 + x1) / 2, (y0 + y1) / 2], zoom);
}

const NO_PADDING = Object.freeze({ top: 0, right: 0, bottom: 0, left: 0 });

function visibleArea(size, padding) {
    return { left: padding.left, top: padding.top, right: size.width - padding.right, bottom: size.height - padding.bottom };
}

/** The bbox's ratio (larger side vs the visible area's matching side) for a camera at `zoom`. */
function ratioAt(bbox, zoom, size, padding = NO_PADDING) {
    const v = visibleArea(size, padding);
    const [w, h] = pixelSize(bbox, zoom);
    return Math.max(w / (v.right - v.left), h / (v.bottom - v.top));
}

/** Asserts that `point` sits at the visible area's centre (±tolerance px) under the plan's camera. */
function assertCentred(point, result, size, padding = NO_PADDING, tolerance = 1) {
    const v = visibleArea(size, padding);
    const [x, y] = toScreen(point, result.center, result.zoom, size);
    const cx = (v.left + v.right) / 2;
    const cy = (v.top + v.bottom) / 2;
    assert.ok(Math.abs(x - cx) <= tolerance && Math.abs(y - cy) <= tolerance,
        `expected the box centre at (${cx}, ${cy}) of the visible area, got (${x.toFixed(2)}, ${y.toFixed(2)})`);
}

function assertClose(actual, expected, tolerance, message) {
    assert.ok(Math.abs(actual - expected) <= tolerance, `${message}: expected ${expected} ± ${tolerance}, got ${actual}`);
}

// A desktop map 1000 × 800 at zoom 12 over the Dominican Republic (away from the equator, so latitude distortion counts).
const DESKTOP = Object.freeze({ width: 1000, height: 800 });
const CENTER = Object.freeze([-69.9, 18.5]);
const RIGHT_PANEL = Object.freeze({ top: 0, right: 300, bottom: 0, left: 0 });

function camera(zoom = 12, size = DESKTOP, center = CENTER) {
    return { center: [...center], zoom, size };
}

function planFor(bbox, { zoom = 12, size = DESKTOP, center = CENTER, padding = NO_PADDING, minZoom = 0, zoomSnap = 1 } = {}) {
    return plan({ bbox, center: [...center], zoom, size: { ...size }, padding: { ...padding }, minZoom, zoomSnap });
}

// ── Exports ──────────────────────────────────────────────────────────────────────────────────────────────────────

test('featureFraming exposes plan, measurePadding, the obstruction selectors and the rule constants', () => {
    assert.equal(typeof plan, 'function');
    assert.equal(typeof measurePadding, 'function');
    assert.deepEqual([...framing.OBSTRUCTIONS], ['.properties-panel', '.map-tool-bar', '.selection-notice', '.map-write-rejected']);
    assert.deepEqual({ ...framing.constants }, {
        MIN_RATIO: 0.10, MAX_RATIO: 0.80, TARGET_RATIO: 0.50, POINT_ZOOM: 17, MAX_ZOOM: 18,
        EDGE_MARGIN: 0.10, MIN_VISIBLE_PX: 120, TINY_PX: 4
    });
});

// ── Boxes: no move ───────────────────────────────────────────────────────────────────────────────────────────────

test('a box comfortably inside the visible area (10–80 %) does not move the map', () => {
    const bbox = boxOnScreen({ x: 500, y: 400, w: 300, h: 200 }, camera());
    assertClose(ratioAt(bbox, 12, DESKTOP), 0.3, 0.01, 'test box ratio');

    const result = planFor(bbox);

    assert.equal(result.action, 'none');
    assert.equal(result.zoom, 12);
    assertClose(result.center[0], CENTER[0], 1e-9, 'centre lon');
    assertClose(result.center[1], CENTER[1], 1e-9, 'centre lat');
});

test('a box off centre but fully visible and within the band does not move the map either', () => {
    const bbox = boxOnScreen({ x: 150, y: 650, w: 200, h: 200 }, camera());

    assert.equal(planFor(bbox).action, 'none');
});

test('a box left of a right panel, fully visible, does not move the map', () => {
    const bbox = boxOnScreen({ x: 350, y: 400, w: 300, h: 300 }, camera());

    assert.equal(planFor(bbox, { padding: RIGHT_PANEL }).action, 'none');
});

test('just inside the band (10.05 % and 79.5 %) the map does not move', () => {
    const atMin = boxOnScreen({ x: 500, y: 400, w: 100.5, h: 20 }, camera()); // just over 10 % of 1000
    const atMax = boxOnScreen({ x: 500, y: 400, w: 795, h: 20 }, camera()); // just under 80 % of 1000

    assert.equal(planFor(atMin).action, 'none');
    assert.equal(planFor(atMax).action, 'none');
});

// ── Boxes: pan only ──────────────────────────────────────────────────────────────────────────────────────────────

test('a box behind the desktop properties panel (right 300 px) pans into the visible area, keeping the zoom', () => {
    const bbox = boxOnScreen({ x: 850, y: 400, w: 200, h: 200 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 12);
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a box only partly behind the right panel pans too', () => {
    const bbox = boxOnScreen({ x: 650, y: 400, w: 200, h: 200 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 12);
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a box behind a phone bottom sheet (60 % of the height) pans into the visible area, keeping the zoom', () => {
    const phone = { width: 400, height: 800 };
    const sheet = { top: 0, right: 0, bottom: 480, left: 0 };
    const bbox = boxOnScreen({ x: 200, y: 600, w: 100, h: 100 }, camera(14, phone));

    const result = planFor(bbox, { zoom: 14, size: phone, padding: sheet });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 14);
    assertCentred(bboxCentre(bbox), result, phone, sheet);
});

test('a box under the top tool bar pans below it; the centre offset follows top and left padding too', () => {
    const padding = { top: 60, right: 300, bottom: 0, left: 40 };
    const bbox = boxOnScreen({ x: 400, y: 40, w: 160, h: 120 }, camera());

    const result = planFor(bbox, { padding });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 12);
    assertCentred(bboxCentre(bbox), result, DESKTOP, padding);
});

test('a box far off screen at a good size pans to it, keeping the zoom', () => {
    const bbox = boxOnScreen({ x: 6000, y: -3500, w: 300, h: 300 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 12);
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a fractional current zoom is kept as it is by a pan', () => {
    const bbox = boxOnScreen({ x: 850, y: 400, w: 200, h: 200 }, camera(12.4));

    const result = planFor(bbox, { zoom: 12.4, padding: RIGHT_PANEL, zoomSnap: 0 });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 12.4);
});

// ── Boxes: re-zoom at 50 % ───────────────────────────────────────────────────────────────────────────────────────

test('a box too small (< 10 %) zooms in to about 50 %, floored to whole zooms with zoomSnap 1, centred', () => {
    const bbox = boxOnScreen({ x: 300, y: 250, w: 40, h: 10 }, camera());
    assertClose(ratioAt(bbox, 12, DESKTOP), 0.04, 0.002, 'test box ratio');

    const result = planFor(bbox);

    assert.equal(result.action, 'zoom');
    assert.ok(Number.isInteger(result.zoom), `zoomSnap 1 gives a whole zoom, got ${result.zoom}`);
    assert.ok(result.zoom > 12);
    const ratio = ratioAt(bbox, result.zoom, DESKTOP);
    assert.ok(ratio <= 0.5 + 1e-6 && ratio > 0.25, `ratio at the target zoom ${result.zoom} is ${ratio}`);
    assertCentred(bboxCentre(bbox), result, DESKTOP);
});

test('a box too small zooms to exactly 50 % with zoomSnap 0 (continuous)', () => {
    const bbox = boxOnScreen({ x: 300, y: 250, w: 40, h: 10 }, camera());

    const result = planFor(bbox, { zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assertClose(ratioAt(bbox, result.zoom, DESKTOP), 0.5, 0.005, 'ratio at the target zoom');
    assertCentred(bboxCentre(bbox), result, DESKTOP);
});

test('a box too small floors to multiples of a fractional zoomSnap', () => {
    const bbox = boxOnScreen({ x: 300, y: 250, w: 40, h: 10 }, camera());

    const result = planFor(bbox, { zoomSnap: 0.5 });

    assert.equal(result.action, 'zoom');
    assertClose(result.zoom * 2, Math.round(result.zoom * 2), 1e-9, 'zoom is a multiple of 0.5');
    const ratio = ratioAt(bbox, result.zoom, DESKTOP);
    assert.ok(ratio <= 0.5 + 1e-6 && ratio > 0.5 / Math.SQRT2 - 1e-6, `ratio at ${result.zoom} is ${ratio}`);
});

test('the ratio is the larger side against its matching side: a tall box is measured against the height', () => {
    // 30 × 60 px on 1000 × 800: 0.03 wide, 0.075 tall → 0.075 rules.
    const bbox = boxOnScreen({ x: 500, y: 400, w: 30, h: 60 }, camera());

    const result = planFor(bbox, { zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    const [w, h] = pixelSize(bbox, result.zoom);
    assertClose(h / 800, 0.5, 0.005, 'height ratio at the target zoom');
    assert.ok(w / 1000 < 0.5, 'the width stays the smaller ratio');
});

test('the ratio is taken against the visible area, not the whole map', () => {
    const bbox = boxOnScreen({ x: 300, y: 400, w: 35, h: 5 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL, zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assertClose(ratioAt(bbox, result.zoom, DESKTOP, RIGHT_PANEL), 0.5, 0.005, 'ratio against the 700-px visible width');
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a box too large (> 80 % but inside the map) zooms out to about 50 %', () => {
    const bbox = boxOnScreen({ x: 500, y: 400, w: 900, h: 300 }, camera());

    const snapped = planFor(bbox);
    const continuous = planFor(bbox, { zoomSnap: 0 });

    assert.equal(snapped.action, 'zoom');
    assert.ok(snapped.zoom < 12);
    const ratio = ratioAt(bbox, snapped.zoom, DESKTOP);
    assert.ok(ratio <= 0.5 + 1e-6 && ratio > 0.25, `ratio at ${snapped.zoom} is ${ratio}`);
    assertCentred(bboxCentre(bbox), snapped, DESKTOP);
    assertClose(ratioAt(bbox, continuous.zoom, DESKTOP), 0.5, 0.005, 'continuous ratio');
});

test('a box larger than the visible area zooms out to about 50 %, centred in the visible area', () => {
    const bbox = boxOnScreen({ x: 500, y: 400, w: 1800, h: 1200 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL });

    assert.equal(result.action, 'zoom');
    const ratio = ratioAt(bbox, result.zoom, DESKTOP, RIGHT_PANEL);
    assert.ok(ratio <= 0.5 + 1e-6 && ratio > 0.25, `ratio at ${result.zoom} is ${ratio}`);
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a box too small and far off screen re-zooms (not just a pan), centred', () => {
    const bbox = boxOnScreen({ x: -4000, y: 2500, w: 20, h: 20 }, camera());

    const result = planFor(bbox, { padding: RIGHT_PANEL, zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assertClose(ratioAt(bbox, result.zoom, DESKTOP, RIGHT_PANEL), 0.5, 0.005, 'ratio at the target zoom');
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a re-zoom never goes above 18', () => {
    // 3 × 3 px at 12 is 192 px at 18 (not tiny) but would need zoom ~19 for 50 %.
    const bbox = boxOnScreen({ x: 500, y: 400, w: 3, h: 3 }, camera());

    const snapped = planFor(bbox);
    const continuous = planFor(bbox, { zoomSnap: 0 });

    assert.equal(snapped.action, 'zoom');
    assert.equal(snapped.zoom, 18);
    assert.equal(continuous.zoom, 18);
    assertCentred(bboxCentre(bbox), snapped, DESKTOP);
});

test('a small box already at zoom 18 and fully visible does not move the map', () => {
    // 60 × 60 px at 18 is under 10 % of the view, but zoom 18 is the cap: nothing to gain by re-centring it.
    const bbox = boxOnScreen({ x: 300, y: 400, w: 60, h: 60 }, camera(18));

    const result = planFor(bbox, { zoom: 18 });

    assert.equal(result.action, 'none');
    assert.equal(result.zoom, 18);
});

test('a small box already at zoom 18 but behind the panel only pans, at 18', () => {
    const bbox = boxOnScreen({ x: 850, y: 400, w: 60, h: 60 }, camera(18));

    const result = planFor(bbox, { zoom: 18, padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 18);
    assertCentred(bboxCentre(bbox), result, DESKTOP, RIGHT_PANEL);
});

test('a re-zoom never goes below the map minimum zoom', () => {
    const bbox = [-170, -60, 170, 60];

    const result = planFor(bbox, { zoom: 4, center: [0, 0], minZoom: 2 });
    const continuous = planFor(bbox, { zoom: 4, center: [0, 0], minZoom: 2.5, zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assert.equal(result.zoom, 2);
    assert.equal(continuous.zoom, 2.5);
});

// ── Points ───────────────────────────────────────────────────────────────────────────────────────────────────────

const POINT = Object.freeze([-69.85, 18.47]);

function pointBox(point = POINT) {
    return [point[0], point[1], point[0], point[1]];
}

test('a point from zoom 12 goes to zoom 17, centred in the visible area', () => {
    const result = planFor(pointBox(), { padding: RIGHT_PANEL });

    assert.equal(result.action, 'zoom');
    assert.equal(result.zoom, 17);
    assertCentred(POINT, result, DESKTOP, RIGHT_PANEL);
});

test('a point from a fractional zoom below 17 goes to 17 with zoomSnap 0', () => {
    const result = planFor(pointBox(), { zoom: 16.6, zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assert.equal(result.zoom, 17);
});

test('a point at zoom 18, well inside the visible area, does not move the map', () => {
    const point = fromScreen([300, 400], CENTER, 18, DESKTOP);

    const result = planFor(pointBox(point), { zoom: 18, padding: RIGHT_PANEL });

    assert.equal(result.action, 'none');
    assert.equal(result.zoom, 18);
});

test('a point at zoom 18 behind the panel pans to it and stays at 18', () => {
    const point = fromScreen([850, 400], CENTER, 18, DESKTOP);

    const result = planFor(pointBox(point), { zoom: 18, padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 18);
    assertCentred(point, result, DESKTOP, RIGHT_PANEL);
});

test('a point at zoom 18 within 10 % of a visible edge pans; just beyond 10 % it does not', () => {
    // Visible area 700 × 800 (right panel): 10 % = 70 px across, 80 px down.
    const nearLeft = fromScreen([50, 400], CENTER, 18, DESKTOP);
    const nearPanel = fromScreen([650, 400], CENTER, 18, DESKTOP);
    const nearBottom = fromScreen([350, 750], CENTER, 18, DESKTOP);
    const clearOfEdges = fromScreen([90, 100], CENTER, 18, DESKTOP);

    for (const point of [nearLeft, nearPanel, nearBottom]) {
        const result = planFor(pointBox(point), { zoom: 18, padding: RIGHT_PANEL });
        assert.equal(result.action, 'pan');
        assert.equal(result.zoom, 18);
        assertCentred(point, result, DESKTOP, RIGHT_PANEL);
    }
    assert.equal(planFor(pointBox(clearOfEdges), { zoom: 18, padding: RIGHT_PANEL }).action, 'none');
});

test('a point at zoom 17 or above is never zoomed out', () => {
    const point = fromScreen([5000, 400], CENTER, 17.5, DESKTOP);

    const at17 = planFor(pointBox(), { zoom: 17 });
    const at175 = planFor(pointBox(point), { zoom: 17.5, zoomSnap: 0 });

    assert.notEqual(at17.action, 'zoom');
    assert.equal(at17.zoom, 17);
    assert.equal(at175.action, 'pan');
    assert.equal(at175.zoom, 17.5);
});

test('a point zoom never goes below the map minimum', () => {
    const result = planFor(pointBox(), { zoom: 12, minZoom: 17.5, zoomSnap: 0 });

    assert.ok(result.zoom >= 17.5, `zoom ${result.zoom}`);
});

test('a tiny box (< 4 px even at zoom 18) is treated as a point', () => {
    // 0.03 px at 12 is 1.9 px at 18: a box would clamp to 18, a point goes to 17.
    const tiny = boxOnScreen({ x: 500, y: 400, w: 0.03, h: 0.02 }, camera());

    const result = planFor(tiny, { padding: RIGHT_PANEL });

    assert.equal(result.action, 'zoom');
    assert.equal(result.zoom, 17);
    assertCentred(bboxCentre(tiny), result, DESKTOP, RIGHT_PANEL);
});

test('a tiny box at zoom 18 near the panel pans like a point instead of re-zooming', () => {
    const tiny = boxOnScreen({ x: 680, y: 400, w: 2, h: 2 }, camera(18));

    const result = planFor(tiny, { zoom: 18, padding: RIGHT_PANEL });

    assert.equal(result.action, 'pan');
    assert.equal(result.zoom, 18);
});

// ── Lines ────────────────────────────────────────────────────────────────────────────────────────────────────────

test('a horizontal line is framed by its length alone', () => {
    const comfortable = boxOnScreen({ x: 500, y: 400, w: 400, h: 0 }, camera());
    const short = boxOnScreen({ x: 500, y: 400, w: 40, h: 0 }, camera());
    assert.equal(short[1], short[3], 'zero height');

    assert.equal(planFor(comfortable).action, 'none', 'a 40 % horizontal line is comfortably visible');
    const result = planFor(short, { zoomSnap: 0 });
    assert.equal(result.action, 'zoom', 'a horizontal line is not a point');
    const [w] = pixelSize(short, result.zoom);
    assertClose(w / 1000, 0.5, 0.005, 'its length at the target zoom against the visible width');
    assertCentred(bboxCentre(short), result, DESKTOP);
});

test('a vertical line is framed by its length alone, against the visible height', () => {
    const comfortable = boxOnScreen({ x: 500, y: 400, w: 0, h: 400 }, camera());
    const short = boxOnScreen({ x: 500, y: 400, w: 0, h: 40 }, camera());
    assert.equal(short[0], short[2], 'zero width');

    assert.equal(planFor(comfortable).action, 'none', 'a 50 % vertical line is comfortably visible');
    const snapped = planFor(short);
    assert.equal(snapped.action, 'zoom', 'a vertical line is not a point');
    const [, hSnapped] = pixelSize(short, snapped.zoom);
    assert.ok(hSnapped / 800 <= 0.5 + 1e-6 && hSnapped / 800 > 0.25, `height ratio at ${snapped.zoom} is ${hSnapped / 800}`);
    const continuous = planFor(short, { zoomSnap: 0 });
    const [, h] = pixelSize(short, continuous.zoom);
    assertClose(h / 800, 0.5, 0.005, 'its length at the target zoom against the visible height');
});

test('a long horizontal line (> 80 % of the width) zooms out by its length', () => {
    const line = boxOnScreen({ x: 500, y: 400, w: 950, h: 0 }, camera());

    const result = planFor(line, { zoomSnap: 0 });

    assert.equal(result.action, 'zoom');
    assert.ok(result.zoom < 12);
    const [w] = pixelSize(line, result.zoom);
    assertClose(w / 1000, 0.5, 0.005, 'length ratio');
});

// ── Visible area under 120 px ────────────────────────────────────────────────────────────────────────────────────

test('when the visible area would be under 120 px wide, the padding is ignored (whole map)', () => {
    const padding = { top: 0, right: 900, bottom: 0, left: 0 };
    const centred = boxOnScreen({ x: 500, y: 400, w: 300, h: 300 }, camera());
    const tooSmallForWholeMap = boxOnScreen({ x: 500, y: 400, w: 40, h: 10 }, camera());

    assert.equal(planFor(centred, { padding }).action, 'none', 'behind the "panel" but visible on the whole map');
    const result = planFor(tooSmallForWholeMap, { padding, zoomSnap: 0 });
    assert.equal(result.action, 'zoom');
    assertClose(ratioAt(tooSmallForWholeMap, result.zoom, DESKTOP), 0.5, 0.005, 'ratio against the whole map');
    assertCentred(bboxCentre(tooSmallForWholeMap), result, DESKTOP);
});

test('when the visible area would be under 120 px tall, the padding is ignored (whole map)', () => {
    const phone = { width: 400, height: 300 };
    const sheet = { top: 0, right: 0, bottom: 200, left: 0 };
    const box = boxOnScreen({ x: 200, y: 200, w: 120, h: 100 }, camera(12, phone));

    assert.equal(planFor(box, { size: phone, padding: sheet }).action, 'none');
});

test('a visible area of exactly 120 px still honours the padding', () => {
    const padding = { top: 0, right: 880, bottom: 0, left: 0 };
    const box = boxOnScreen({ x: 500, y: 400, w: 50, h: 50 }, camera());

    const result = planFor(box, { padding });

    assert.equal(result.action, 'pan');
    assertCentred(bboxCentre(box), result, DESKTOP, padding);
});

// ── Degenerate input ─────────────────────────────────────────────────────────────────────────────────────────────

test('a non-finite bbox never moves the map and never throws', () => {
    for (const bbox of [[NaN, 18, -69, 19], [-70, 18, Infinity, 19], [-70, -Infinity, -69, 19], [-70, 18, -69, NaN]]) {
        const result = planFor(bbox);
        assert.equal(result.action, 'none', JSON.stringify(bbox));
        assert.equal(result.zoom, 12);
        assert.deepEqual([...result.center], [...CENTER]);
    }
});

test('a missing or short bbox never moves the map and never throws', () => {
    for (const bbox of [null, undefined, [], [-70, 18]]) {
        const result = planFor(bbox);
        assert.equal(result.action, 'none', String(bbox));
        assert.equal(result.zoom, 12);
    }
});

// ── measurePadding ───────────────────────────────────────────────────────────────────────────────────────────────

function rect(left, top, width, height) {
    return { left, top, right: left + width, bottom: top + height, width, height, x: left, y: top };
}

function el(r) {
    return { getBoundingClientRect: () => r, getClientRects: () => (r.width > 0 && r.height > 0 ? [r] : []) };
}

/** A map container at (200, 56), 1000 × 800 (the page's sidebar on its left, the top bar above). */
const CONTAINER_RECT = rect(200, 56, 1000, 800);

function containerElement() {
    const container = el(CONTAINER_RECT);
    container.querySelectorAll = queryAll;
    container.querySelector = selector => queryAll(selector)[0] ?? null;
    container.ownerDocument = { querySelectorAll: queryAll, querySelector: container.querySelector };
    return container;
}

function measure(elements, selectors = framing.OBSTRUCTIONS) {
    registry = elements;
    try {
        return { ...measurePadding(containerElement(), [...selectors]) };
    } finally {
        registry = {};
    }
}

test('measurePadding: the desktop properties panel pads the right side', () => {
    const padding = measure({ '.properties-panel': [el(rect(900, 56, 300, 800))] });

    assert.deepEqual(padding, { top: 0, right: 300, bottom: 0, left: 0 });
});

test('measurePadding: a phone bottom sheet pads the bottom', () => {
    const padding = measure({ '.properties-panel': [el(rect(200, 376, 1000, 480))] });

    assert.deepEqual(padding, { top: 0, right: 0, bottom: 480, left: 0 });
});

test('measurePadding: the top-centre tool bar pads the top', () => {
    const padding = measure({ '.map-tool-bar': [el(rect(500, 66, 400, 44))] });

    assert.deepEqual(padding, { top: 54, right: 0, bottom: 0, left: 0 });
});

test('measurePadding: the write-rejected alert and the selection notice count as obstructions', () => {
    const padding = measure({
        '.map-write-rejected': [el(rect(450, 70, 500, 60))],
        '.selection-notice': [el(rect(500, 120, 400, 40))]
    });

    assert.deepEqual(padding, { top: 104, right: 0, bottom: 0, left: 0 });
});

test('measurePadding: an element outside the container is ignored', () => {
    const padding = measure({
        '.properties-panel': [el(rect(1300, 56, 300, 800))],
        '.map-tool-bar': [el(rect(0, 0, 180, 40))]
    });

    assert.deepEqual(padding, { top: 0, right: 0, bottom: 0, left: 0 });
});

test('measurePadding: a hidden (zero-size) element is ignored', () => {
    const padding = measure({
        '.properties-panel': [el(rect(900, 56, 0, 0))],
        '.map-tool-bar': [el(rect(600, 70, 0, 44))]
    });

    assert.deepEqual(padding, { top: 0, right: 0, bottom: 0, left: 0 });
});

test('measurePadding: an element overhanging the container counts only for its intersection', () => {
    // A panel 300 px wide sticking 100 px out past the container's right edge covers 200 px of it.
    const padding = measure({ '.properties-panel': [el(rect(1000, 56, 300, 800))] });

    assert.deepEqual(padding, { top: 0, right: 200, bottom: 0, left: 0 });
});

test('measurePadding: two obstructions on the same side keep the larger', () => {
    const padding = measure({
        '.properties-panel': [el(rect(900, 56, 300, 800))],
        '.map-write-rejected': [el(rect(1000, 300, 200, 300))],
        '.map-tool-bar': [el(rect(500, 66, 400, 44))],
        '.selection-notice': [el(rect(550, 66, 300, 80))]
    });

    assert.deepEqual(padding, { top: 90, right: 300, bottom: 0, left: 0 });
});

test('measurePadding: only the given selectors are measured', () => {
    const padding = measure({ '.properties-panel': [el(rect(900, 56, 300, 800))], '.map-tool-bar': [el(rect(500, 66, 400, 44))] },
        ['.map-tool-bar']);

    assert.deepEqual(padding, { top: 54, right: 0, bottom: 0, left: 0 });
});

test('measurePadding then plan: a feature behind the measured panel pans into the rest of the map', () => {
    const padding = measure({ '.properties-panel': [el(rect(900, 56, 300, 800))], '.map-tool-bar': [el(rect(500, 66, 400, 44))] });
    const bbox = boxOnScreen({ x: 820, y: 300, w: 150, h: 150 }, camera());

    const result = planFor(bbox, { padding });

    assert.equal(result.action, 'pan');
    assertCentred(bboxCentre(bbox), result, DESKTOP, padding);
    const [x] = toScreen(bboxCentre(bbox), result.center, result.zoom, DESKTOP);
    assert.ok(x + 75 < 700, 'the whole box ends left of the panel');
});
