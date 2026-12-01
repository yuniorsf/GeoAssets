// Tinted icons (XD01-510): the pure helpers of geoassets.maplibre.js, and geoassets.js's tinted Leaflet marker in a sandbox.
// Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.maplibre.tint.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import {
    MARKER_IMAGE_PREFIX, MARKER_ICON_PREFIX, MARKER_ICON_TINT_PREFIX, MARKER_SDF, MARKER_BASE_RADIUS, ICON_LIMITS,
    MARKER_LAYER_SUFFIX, PLAIN_ICON_LAYER_SUFFIX, FEATURE_LAYERS, iconImageId, tintedIconImageId, tintedIconCanvasOf,
    iconCanvasOf, distanceTransform, alphaSdf, isSdfMarker, isPlainIconLayer, statePaintOf, markerTintExpression,
    markerCatalogExpression, markerImageOf, markerImageExpression, markerTintKinds, markerLayerOf, markerLayersOf,
    compileTileSetScope, effectiveStyle, toSourceFeature, ruleExpression, typeScopeOf, scopeVisibilityFilter
} from '../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js';

const MAPLIBRE_JS = fileURLToPath(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js', import.meta.url));
const LEAFLET_JS = fileURLToPath(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url));

const eq = (attribute, value) => ({ attribute, operator: 'equals', value });
const marker = (shape, iconUrl = null, tint = null) => ({ shape, iconUrl, tint });
const PAGE = 'https://app.example.com/map/index.html';
const close = (actual, expected, message) => assert.ok(Math.abs(actual - expected) < 1e-9, `${message ?? ''} ${actual} ≈ ${expected}`);

// Deterministic pseudo-random numbers (mulberry32).
function random(seed) {
    let a = seed >>> 0;
    return () => {
        a = (a + 0x6D2B79F5) >>> 0;
        let t = a;
        t = Math.imul(t ^ (t >>> 15), t | 1);
        t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
        return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
    };
}

// ─── Constants and ids ──────────────────────────────────────────────────────────────────────────────────────────────

test('MARKER_ICON_TINT_PREFIX is under the icon (and so the marker) prefix — styleimagemissing still sees a tinted image', () => {
    assert.equal(MARKER_ICON_TINT_PREFIX, 'geoassets-marker-icon-tint-');
    assert.ok(MARKER_ICON_TINT_PREFIX.startsWith(MARKER_ICON_PREFIX));
    assert.ok(MARKER_ICON_TINT_PREFIX.startsWith(MARKER_IMAGE_PREFIX));
});

test('the layer suffixes: SDF markers in {circle}-marker, plain icons in {circle}-marker-icon; the overlay\'s own plain icon layer', () => {
    assert.equal(MARKER_LAYER_SUFFIX, '-marker');
    assert.equal(PLAIN_ICON_LAYER_SUFFIX, '-marker-icon');
    assert.equal(FEATURE_LAYERS.marker, 'geoassets-features-marker');
    assert.equal(FEATURE_LAYERS.markerIcon, 'geoassets-features-marker-icon');
    assert.ok(Object.isFrozen(FEATURE_LAYERS));
});

test('tintedIconImageId: stable, distinct from the URL\'s plain id and across URLs, the same hash and length', () => {
    const href = 'https://gw.example.com/icons/pole.svg';
    const tinted = tintedIconImageId(href);
    assert.equal(tinted, tintedIconImageId(href), 'stable');
    assert.notEqual(tinted, iconImageId(href), 'a tinted and a plain use of one URL are two images');
    assert.ok(tinted.startsWith(MARKER_ICON_TINT_PREFIX));
    assert.equal(tinted.slice(MARKER_ICON_TINT_PREFIX.length), iconImageId(href).slice(MARKER_ICON_PREFIX.length));
    assert.match(tinted, /^geoassets-marker-icon-tint-[0-9a-f]{8}-[0-9a-z]+$/);
    assert.notEqual(tintedIconImageId('https://gw.example.com/icons/a.svg'), tintedIconImageId('https://gw.example.com/icons/b.svg'));

    const plainPattern = /^geoassets-marker-icon-[0-9a-f]{8}-[0-9a-z]+$/;
    const rnd = random(510);
    for (let i = 0; i < 200; i++) {
        const url = 'https://gw.example.com/i/' + Math.floor(rnd() * 1e9).toString(36) + '.png';
        assert.match(iconImageId(url), plainPattern);
        assert.doesNotMatch(tintedIconImageId(url), plainPattern, 'no tinted id is ever a plain one');
    }
});

// ─── isSdfMarker / isPlainIconLayer / statePaintOf ──────────────────────────────────────────────────────────────────

test('isSdfMarker: a built-in shape, or a tinted icon — never a circle or a plain icon', () => {
    const cases = [
        [{}, false],
        [null, false],
        [undefined, false],
        [{ markerShape: 'circle', iconUrl: '/p.svg', iconTint: true }, false],
        [{ markerShape: 'triangle' }, true],
        [{ markerShape: 'STAR', iconTint: false }, true],
        [{ markerShape: 'square', iconUrl: '/p.svg', iconTint: false }, true],
        [{ iconUrl: '/p.svg' }, false],
        [{ iconUrl: '/p.svg', iconTint: false }, false],
        [{ iconUrl: '/p.svg', iconTint: true }, true],
        [{ markerShape: 'icon', iconUrl: '/p.svg', iconTint: true }, true],
        [{ markerShape: 'icon', iconUrl: '/p.svg', iconTint: 'true' }, false],
        [{ markerShape: 'icon', iconUrl: '/p.svg', iconTint: 1 }, false],
        [{ markerShape: 'icon', iconTint: true }, false],
        [{ markerShape: 'icon', iconUrl: '  ', iconTint: true }, false]
    ];
    cases.forEach(([style, expected]) => assert.equal(isSdfMarker(style), expected, JSON.stringify(style)));
});

test('isPlainIconLayer: the overlay\'s plain icon layer and any {circle}-marker-icon — not the SDF marker layers', () => {
    assert.equal(isPlainIconLayer('geoassets-features-marker-icon'), true);
    assert.equal(isPlainIconLayer('abc-point-marker-icon'), true);
    assert.equal(isPlainIconLayer('geoassets-silo:coelba.local/abc-point-marker-icon'), true);
    assert.equal(isPlainIconLayer('geoassets-features-marker'), false);
    assert.equal(isPlainIconLayer('abc-point-marker'), false);
    assert.equal(isPlainIconLayer('abc-point'), false);
    assert.equal(isPlainIconLayer('abc-point-marker-icons'), false);
    assert.equal(isPlainIconLayer(''), false);
});

test('statePaintOf: a plain icon layer\'s state is its opacity only; every other layer keeps its type\'s state paint', () => {
    const sdf = statePaintOf('abc-point-marker', 'symbol');
    assert.deepEqual(Object.keys(sdf).sort(), ['icon-color', 'icon-halo-color', 'icon-halo-width', 'icon-opacity']);
    const plain = statePaintOf('abc-point-marker-icon', 'symbol');
    assert.deepEqual(Object.keys(plain), ['icon-opacity'], 'an untinted icon takes no state color');
    assert.equal(plain['icon-opacity'], sdf['icon-opacity'], 'the same opacity rule');
    assert.deepEqual(Object.keys(statePaintOf(FEATURE_LAYERS.markerIcon, 'symbol')), ['icon-opacity']);
    assert.equal(statePaintOf(FEATURE_LAYERS.marker, 'symbol'), sdf, 'the overlay\'s SDF marker layer: colors too');
    assert.equal(statePaintOf('abc-point-marker-icon', 'circle'), statePaintOf('abc-point', 'circle'), 'only a symbol layer is narrowed');
    assert.ok(statePaintOf('abc-point', 'circle')['circle-color']);
    assert.equal(statePaintOf('x', 'heatmap'), undefined);
});

// ─── tintedIconCanvasOf ─────────────────────────────────────────────────────────────────────────────────────────────

test('tintedIconCanvasOf: the built-ins\' square (64 px at 2) at a device pixel ratio of 1, oversampled ×2, capped at 128 px', () => {
    const logical = MARKER_SDF.size / MARKER_SDF.pixelRatio;
    assert.equal(logical, 32);
    const one = tintedIconCanvasOf(32, 32, 1);
    assert.deepEqual({ size: one.size, pixelRatio: one.pixelRatio }, { size: MARKER_SDF.size, pixelRatio: MARKER_SDF.pixelRatio });
    assert.deepEqual({ ...tintedIconCanvasOf(32, 32, 1.5) }, { size: 96, pixelRatio: 3, x: 12, y: 12, w: 72, h: 72 });
    [2, 3, 4, 10].forEach(dpr => {
        const box = tintedIconCanvasOf(32, 32, dpr);
        assert.equal(box.size, ICON_LIMITS.maxPixels, `dpr ${dpr}: capped`);
        assert.equal(box.pixelRatio, ICON_LIMITS.maxPixels / logical);
    });
    [0, -1, Number.NaN, Infinity, undefined, null, '2'].forEach(dpr =>
        assert.equal(tintedIconCanvasOf(32, 32, dpr).size, 64, `dpr ${String(dpr)}: as 1`));
});

test('tintedIconCanvasOf: the image fitted into the middle 2 × MARKER_BASE_RADIUS logical px, aspect kept, centred', () => {
    const square = tintedIconCanvasOf(10, 10, 1);
    assert.deepEqual({ ...square }, { size: 64, pixelRatio: 2, x: 8, y: 8, w: 48, h: 48 });
    assert.equal(square.w / square.pixelRatio, 2 * MARKER_BASE_RADIUS, '24 logical px');

    const wide = tintedIconCanvasOf(200, 100, 1);
    assert.deepEqual({ ...wide }, { size: 64, pixelRatio: 2, x: 8, y: 20, w: 48, h: 24 });
    const tall = tintedIconCanvasOf(30, 90, 1);
    assert.deepEqual({ ...tall }, { size: 64, pixelRatio: 2, x: 24, y: 8, w: 16, h: 48 });

    const rnd = random(7);
    for (let i = 0; i < 300; i++) {
        const w = 1 + Math.floor(rnd() * 2000), h = 1 + Math.floor(rnd() * 2000), dpr = 0.5 + rnd() * 3;
        const box = tintedIconCanvasOf(w, h, dpr);
        const inner = 2 * MARKER_BASE_RADIUS * box.pixelRatio;
        assert.ok(box.size <= ICON_LIMITS.maxPixels && box.size >= 1, `${w}×${h}@${dpr}: size ${box.size}`);
        assert.ok(Math.max(box.w, box.h) <= Math.round(inner) && Math.max(box.w, box.h) >= Math.floor(inner) - 1, `${w}×${h}@${dpr}: fits the inner square`);
        assert.ok(box.x >= 0 && box.y >= 0 && box.x + box.w <= box.size && box.y + box.h <= box.size, `${w}×${h}@${dpr}: inside`);
        const scale = inner / Math.max(w, h);
        assert.ok((Math.abs(box.w - w * scale) <= 0.5 || box.w === 1) && (Math.abs(box.h - h * scale) <= 0.5 || box.h === 1),
            `${w}×${h}@${dpr}: aspect kept to the rounding (at least a pixel)`);
        assert.ok(Math.abs((box.size - box.w) - 2 * box.x) <= 1 && Math.abs((box.size - box.h) - 2 * box.y) <= 1, 'centred');
    }
});

test('tintedIconCanvasOf: null for an image without a size; differs from iconCanvasOf\'s (room for the halo)', () => {
    [[0, 10], [10, 0], [-1, 5], [Number.NaN, 5], [5, undefined]].forEach(([w, h]) => assert.equal(tintedIconCanvasOf(w, h, 1), null, `${w}×${h}`));
    const plain = iconCanvasOf(32, 32, 1), tinted = tintedIconCanvasOf(32, 32, 1);
    assert.ok(tinted.w / tinted.size < plain.w / plain.size, 'a tinted icon leaves a margin for its halo');
});

// ─── distanceTransform ──────────────────────────────────────────────────────────────────────────────────────────────

const INF = distanceTransform.INF;

function bruteForce(cells, width, height) {
    const out = new Float64Array(width * height);
    for (let y = 0; y < height; y++) {
        for (let x = 0; x < width; x++) {
            let best = Infinity;
            for (let qy = 0; qy < height; qy++) {
                for (let qx = 0; qx < width; qx++) {
                    if (cells[qy * width + qx] === 0) best = Math.min(best, (x - qx) ** 2 + (y - qy) ** 2);
                }
            }
            out[y * width + x] = best;
        }
    }
    return out;
}

test('distanceTransform: exactly the brute-force squared distance to the nearest feature cell, on random grids', () => {
    assert.ok(INF >= 1e20, 'INF is far beyond any squared distance');
    const rnd = random(1201);
    const sizes = [[1, 1], [1, 9], [9, 1], [2, 2], [7, 5], [5, 7], [13, 13], [16, 3], [31, 17]];
    sizes.forEach(([width, height]) => {
        for (let trial = 0; trial < 12; trial++) {
            const density = [0.02, 0.1, 0.3, 0.6, 0.95][trial % 5];
            const cells = new Float64Array(width * height).map(() => (rnd() < density ? 0 : INF));
            const expected = bruteForce(cells, width, height);
            const grid = Float64Array.from(cells);
            const result = distanceTransform(grid, width, height);
            assert.equal(result, grid, 'in place, the grid returned');
            for (let i = 0; i < grid.length; i++) {
                if (expected[i] === Infinity) assert.ok(grid[i] >= INF, `${width}×${height} #${trial} cell ${i}: no feature → at least INF`);
                else assert.equal(grid[i], expected[i], `${width}×${height} #${trial} cell ${i}`);
            }
        }
    });
});

test('distanceTransform: a lone feature gives the squared distances around it; none leaves every cell at least INF; empty is fine', () => {
    const width = 5, height = 4;
    const grid = new Float64Array(width * height).fill(INF);
    grid[1 * width + 2] = 0;
    distanceTransform(grid, width, height);
    assert.deepEqual([...grid], [
        5, 2, 1, 2, 5,
        4, 1, 0, 1, 4,
        5, 2, 1, 2, 5,
        8, 5, 4, 5, 8
    ]);

    const none = new Float64Array(12).fill(INF);
    distanceTransform(none, 4, 3);
    assert.ok(none.every(v => v >= INF && Number.isFinite(v)), 'no feature: still at least INF, never NaN or Infinity');
    assert.equal(distanceTransform(new Float64Array(0), 0, 0).length, 0);
});

test('distanceTransform: deterministic', () => {
    const rnd = random(42);
    const cells = new Float64Array(19 * 23).map(() => (rnd() < 0.2 ? 0 : INF));
    assert.deepEqual(distanceTransform(Float64Array.from(cells), 19, 23), distanceTransform(Float64Array.from(cells), 19, 23));
});

// ─── alphaSdf ───────────────────────────────────────────────────────────────────────────────────────────────────────

function rgbaOf(width, height, opaque) {
    const data = new Uint8ClampedArray(width * height * 4);
    for (let y = 0; y < height; y++) {
        for (let x = 0; x < width; x++) {
            const i = (y * width + x) * 4;
            data[i] = 10; data[i + 1] = 200; data[i + 2] = 30;
            data[i + 3] = opaque(x, y);
        }
    }
    return data;
}
const alpha = (sdf, x, y) => sdf.data[(y * sdf.width + x) * 4 + 3];
const step = (pixelRatio = MARKER_SDF.pixelRatio) => MARKER_SDF.pixelRatio / (8 * pixelRatio);
const expectedAlpha = (distance, pixelRatio) => Math.round(Math.max(0, Math.min(1, 0.75 - distance * step(pixelRatio))) * 255);

test('alphaSdf: a white RGBA image of the same size, its alpha the distance field', () => {
    const sdf = alphaSdf(rgbaOf(9, 6, x => (x < 4 ? 255 : 0)), 9, 6);
    assert.equal(sdf.width, 9);
    assert.equal(sdf.height, 6);
    assert.ok(sdf.data instanceof Uint8Array);
    assert.equal(sdf.data.length, 9 * 6 * 4);
    for (let i = 0; i < sdf.data.length; i += 4) {
        assert.deepEqual([sdf.data[i], sdf.data[i + 1], sdf.data[i + 2]], [255, 255, 255], `pixel ${i / 4} is white whatever the icon's colors`);
    }
});

test('alphaSdf: the silhouette is alpha ≥ 128 — 128 is inside, 127 outside', () => {
    const inside = alphaSdf(rgbaOf(5, 5, (x, y) => (x === 2 && y === 2 ? 128 : 0)), 5, 5);
    const outside = alphaSdf(rgbaOf(5, 5, (x, y) => (x === 2 && y === 2 ? 127 : 0)), 5, 5);
    assert.ok(alpha(inside, 2, 2) > 191, 'alpha 128: an inside pixel');
    assert.equal(alpha(inside, 2, 2), expectedAlpha(-0.5));
    assert.ok(outside.data.every((v, i) => i % 4 !== 3 || v === 0), 'alpha 127: no silhouette at all');
});

test('alphaSdf: across an edge the field is 0.75 halfway — 1/8 per pixel on either side at the built-ins\' pixel ratio', () => {
    const width = 20;
    const sdf = alphaSdf(rgbaOf(width, 1, x => (x < 10 ? 255 : 0)), width, 1);
    const inner = alpha(sdf, 9, 0), outer = alpha(sdf, 10, 0);
    assert.equal(inner, expectedAlpha(-0.5), 'the last inside pixel: 0.75 + 1/16');
    assert.equal(outer, expectedAlpha(0.5), 'the first outside pixel: 0.75 − 1/16');
    assert.ok(Math.abs((inner + outer) / 2 / 255 - 0.75) <= 1 / 255, 'the edge itself: 0.75 (to a byte)');
    assert.deepEqual([alpha(sdf, 11, 0), alpha(sdf, 12, 0)], [expectedAlpha(1.5), expectedAlpha(2.5)], 'one pixel further: 1/8 less');
    assert.ok(Math.abs(alpha(sdf, 11, 0) - alpha(sdf, 12, 0) - 255 / 8) <= 1);
    assert.equal(alpha(sdf, 16, 0), 0, 'past 6 px out: nothing (the halo\'s room)');
    for (let x = 1; x < width; x++) assert.ok(alpha(sdf, x, 0) <= alpha(sdf, x - 1, 0), `monotonic from inside to outside at ${x}`);
    assert.equal(alpha(sdf, 0, 0), 255, 'deep inside: opaque');
});

test('alphaSdf: radially monotonic around a disc — inside ≥ edge ≥ outside', () => {
    const size = 33, c = 16, r = 9;
    const sdf = alphaSdf(rgbaOf(size, size, (x, y) => ((x - c) ** 2 + (y - c) ** 2 <= r * r ? 255 : 0)), size, size);
    for (let x = c + 1; x < size; x++) assert.ok(alpha(sdf, x, c) <= alpha(sdf, x - 1, c), `→ ${x}`);
    for (let y = c + 1; y < size; y++) assert.ok(alpha(sdf, c, y) <= alpha(sdf, c, y - 1), `↓ ${y}`);
    for (let d = 1; d < c; d++) assert.ok(alpha(sdf, c + d, c + d) <= alpha(sdf, c + d - 1, c + d - 1), `↘ ${d}`);
    assert.ok(alpha(sdf, c, c) === 255 && alpha(sdf, 0, 0) === 0);
    assert.ok(alpha(sdf, c + r, c) > 191 && alpha(sdf, c + r + 1, c) < 191, 'the edge between r and r + 1');
});

test('alphaSdf: a hole stays a hole — its centre outside, its rim\'s pixels inside', () => {
    const size = 21;
    const ring = (x, y) => {
        const d = Math.max(Math.abs(x - 10), Math.abs(y - 10));
        return d >= 3 && d <= 7 ? 255 : 0;
    };
    const sdf = alphaSdf(rgbaOf(size, size, ring), size, size);
    assert.ok(alpha(sdf, 10, 10) < 191, 'the hole\'s centre is outside the silhouette');
    assert.equal(alpha(sdf, 10, 10), expectedAlpha(Math.sqrt(9) - 0.5), 'three pixels from the rim');
    assert.equal(alpha(sdf, 12, 10), expectedAlpha(0.5), 'the hole pixel next to the rim');
    assert.equal(alpha(sdf, 13, 10), expectedAlpha(-0.5), 'the rim pixel next to the hole');
    assert.ok(alpha(sdf, 5, 10) > alpha(sdf, 13, 10), 'the middle of the rim is deeper inside');
    assert.ok(alpha(sdf, 10, 10) < alpha(sdf, 12, 10), 'deeper into the hole, lower');
});

test('alphaSdf: a one-pixel line survives — every line pixel inside, both sides outside', () => {
    const width = 15, height = 9;
    const sdf = alphaSdf(rgbaOf(width, height, x => (x === 7 ? 255 : 0)), width, height);
    for (let y = 0; y < height; y++) {
        assert.equal(alpha(sdf, 7, y), expectedAlpha(-0.5), `line pixel ${y}`);
        assert.ok(alpha(sdf, 7, y) > 191);
        assert.equal(alpha(sdf, 6, y), expectedAlpha(0.5));
        assert.equal(alpha(sdf, 8, y), expectedAlpha(0.5));
    }
    const diagonal = alphaSdf(rgbaOf(9, 9, (x, y) => (x === y ? 255 : 0)), 9, 9);
    for (let i = 0; i < 9; i++) assert.ok(alpha(diagonal, i, i) > 191, `a one-pixel diagonal survives at ${i}`);
});

test('alphaSdf: no opaque pixel → alpha 0 everywhere; all opaque → 255 everywhere; transparent pixels\' colors never matter', () => {
    const empty = alphaSdf(rgbaOf(12, 7, () => 0), 12, 7);
    assert.ok(empty.data.every((v, i) => (i % 4 === 3 ? v === 0 : v === 255)));
    const full = alphaSdf(rgbaOf(12, 7, () => 255), 12, 7);
    assert.ok(full.data.every(v => v === 255));
    const tinted = rgbaOf(6, 6, x => (x < 3 ? 200 : 0));
    const recoloured = Uint8ClampedArray.from(tinted).map((v, i) => (i % 4 === 3 ? v : 255 - v));
    assert.deepEqual(alphaSdf(recoloured, 6, 6).data, alphaSdf(tinted, 6, 6).data, 'only the alpha counts');
    assert.equal(alphaSdf(new Uint8ClampedArray(0), 0, 0).data.length, 0);
});

test('alphaSdf: deterministic', () => {
    const rnd = random(99);
    const rgba = new Uint8ClampedArray(24 * 24 * 4).map(() => Math.floor(rnd() * 256));
    assert.deepEqual(alphaSdf(rgba, 24, 24).data, alphaSdf(Uint8ClampedArray.from(rgba), 24, 24).data);
});

test('alphaSdf: the per-pixel step scales by the pixel ratio — the halo as wide in logical px at any ratio', () => {
    const rgba = rgbaOf(40, 1, x => (x < 10 ? 255 : 0));
    const at2 = alphaSdf(rgba, 40, 1);
    const atDefault = alphaSdf(rgba, 40, 1, MARKER_SDF.pixelRatio);
    assert.deepEqual(at2.data, atDefault.data, 'the default is the built-ins\' ratio');
    const at4 = alphaSdf(rgba, 40, 1, 4);
    assert.equal(alpha(at4, 10, 0), expectedAlpha(0.5, 4), '1/16 per pixel at 4');
    assert.equal(alpha(at4, 12, 0), expectedAlpha(2.5, 4));
    assert.equal(alpha(at4, 22, 0), 0, '12 px out at 4 = 6 logical px');
    assert.ok(alpha(at4, 21, 0) > 0);
    assert.equal(alpha(at2, 16, 0), 0);
    [0, -2, Number.NaN, Infinity].forEach(r => assert.deepEqual(alphaSdf(rgba, 40, 1, r).data, at2.data, `ratio ${r}: the default`));
});

test('alphaSdf of a tintedIconCanvasOf square at a ratio of 1 is the built-ins\' 64 px grid', () => {
    const box = tintedIconCanvasOf(24, 24, 1);
    const rgba = rgbaOf(box.size, box.size, (x, y) => (x >= box.x && x < box.x + box.w && y >= box.y && y < box.y + box.h ? 255 : 0));
    const sdf = alphaSdf(rgba, box.size, box.size, box.pixelRatio);
    assert.equal(sdf.width, MARKER_SDF.size);
    assert.equal(alpha(sdf, 0, 0), 0, 'the corner: room for the halo');
    assert.equal(alpha(sdf, 32, 32), 255);
});

// ─── effectiveStyle / toSourceFeature ───────────────────────────────────────────────────────────────────────────────

const resolved = extra => ({ color: '#f00', weight: 2, radius: 6, fillColor: '#0f0', fillOpacity: 0.5, dashArray: null, iconUrl: null, ...extra });
const point = { id: 7, geometry: { type: 'Point', coordinates: [-38.5, -12.9] }, properties: { assetTypeId: 'poste' } };

test('effectiveStyle: iconTint is true only for a resolved style\'s true', () => {
    const f = { properties: { assetTypeId: 't' } };
    assert.equal(effectiveStyle(f, null, resolved({ iconTint: true })).iconTint, true);
    [false, 'true', 1, null, undefined].forEach(v => assert.equal(effectiveStyle(f, null, resolved({ iconTint: v })).iconTint, false, String(v)));
    assert.equal(effectiveStyle(f, null, resolved({})).iconTint, false);
    assert.notEqual(effectiveStyle(f, { t: '#123456' }, null).iconTint, true, 'no resolved style: untinted');
});

test('toSourceFeature: __markerSdf marks the SDF images — a built-in shape, a tinted icon — never a plain icon or a circle', () => {
    const builtIn = toSourceFeature(point, effectiveStyle(point, null, resolved({ markerShape: 'triangle' }))).properties;
    assert.equal(builtIn.__marker, 'geoassets-marker-triangle');
    assert.equal(builtIn.__markerSdf, true);

    const tintedStyle = effectiveStyle(point, null, resolved({ iconUrl: '/icons/pole.svg', iconTint: true, rotation: 20 }));
    const tinted = toSourceFeature(point, tintedStyle, () => 'tinted-id').properties;
    assert.equal(tinted.__marker, 'tinted-id');
    assert.equal(tinted.__markerSdf, true);
    assert.equal(tinted.__rotate, 20, 'rotated as a built-in');

    const plain = toSourceFeature(point, effectiveStyle(point, null, resolved({ iconUrl: '/icons/pole.svg' })), () => 'plain-id').properties;
    assert.equal(plain.__marker, 'plain-id');
    assert.equal('__markerSdf' in plain, false);

    const circle = toSourceFeature(point, effectiveStyle(point, null, resolved({ iconTint: true }))).properties;
    ['__marker', '__markerSdf'].forEach(p => assert.equal(p in circle, false, `a tinted circle: no ${p}`));

    const loading = toSourceFeature(point, tintedStyle).properties;
    ['__marker', '__markerSdf'].forEach(p => assert.equal(p in loading, false, `a tinted icon without the map: a circle, no ${p}`));
    assert.equal('__markerSdf' in toSourceFeature(point, tintedStyle, () => '').properties, false, 'no image: none');
});

test('toSourceFeature: a tinted icon\'s offset is in icon-size units, as a built-in\'s', () => {
    const props = toSourceFeature(point, effectiveStyle(point, null, resolved({ iconUrl: '/p.svg', iconTint: true, offsetX: 3, offsetY: -6 })), () => 'id').properties;
    assert.deepEqual(props.__iconOffset, [6, -12]);
});

// ─── markerImageOf / markerTintExpression / markerImageExpression ───────────────────────────────────────────────────

const POSTE = 'E3B0C442-98FC-1C14-9AFB-F4C8996FB924';
const posteId = POSTE.toLowerCase();
const overCapacity = eq('occupancyClass', 'OverCapacity');
const layerA = '0f1e2d3c-0000-0000-0000-00000000000a', layerB = '0f1e2d3c-0000-0000-0000-00000000000b';

// A lookup that knows both images of every URL it is given; records what it was asked.
function lookup(urls) {
    const calls = [];
    const fn = (url, tinted) => {
        calls.push([url, tinted]);
        return urls.includes(url) ? (tinted === true ? 'tint:' : 'plain:') + url : null;
    };
    fn.calls = calls;
    return fn;
}

test('markerImageOf: a tint (\'tint\' or true) asks for the icon\'s tinted image; anything else its plain one; shapes ignore it', () => {
    const ids = lookup(['/p.svg']);
    assert.equal(markerImageOf(null, '/p.svg', ids, 'tint'), 'tint:/p.svg');
    assert.equal(markerImageOf('icon', '/p.svg', ids, true), 'tint:/p.svg');
    ['', 'plain', false, undefined, null, 'TINT'].forEach(t => assert.equal(markerImageOf(null, '/p.svg', ids, t), 'plain:/p.svg', String(t)));
    assert.equal(markerImageOf(null, '/p.svg', ids), 'plain:/p.svg', 'no tint argument: as XD01-509');
    assert.equal(markerImageOf('star', '/p.svg', ids, 'tint'), 'geoassets-marker-star');
    assert.equal(markerImageOf('circle', '/p.svg', ids, 'tint'), '');
    assert.equal(markerImageOf('icon', '', ids, 'tint'), '', 'no URL: a circle');
    assert.equal(markerImageOf(null, '/x.svg', ids, 'tint'), '', 'not ready: a circle');
    assert.equal(markerImageOf(null, '/p.svg', null, 'tint'), '');
});

test('markerTintExpression: the catalog\'s \'tint\' member — none is \'\'; a constant when nothing varies', () => {
    assert.equal(markerTintExpression(null, null), '');
    assert.equal(markerTintExpression({ type: marker(null, '/p.svg'), layers: [], rules: [] }, null), '');
    assert.equal(markerTintExpression({ type: marker(null, '/p.svg', true), layers: [], rules: [] }, null), 'tint');
    assert.equal(markerTintExpression({ type: marker(null, '/p.svg', false), layers: [], rules: [] }, null), '', 'the catalog\'s false is untinted');
    assert.equal(markerTintExpression({ type: marker(null, '/p.svg', 'true'), layers: [], rules: [] }, null), '', 'only true');
    const allTinted = { type: marker(null, '/p.svg', true), layers: [], rules: [{ conditions: [overCapacity], marker: marker(null, '/r.svg', true) }] };
    assert.equal(markerTintExpression(allTinted, null), 'tint');
});

test('markerTintExpression: rules that differ are a case; a feature\'s own layer a match on its layerId — as markerCatalogExpression', () => {
    const byRule = { type: marker(null, '/p.svg', true), layers: [], rules: [{ conditions: [overCapacity], marker: marker(null, '/r.svg') }] };
    assert.deepEqual(markerTintExpression(byRule, null), ['case', ruleExpression({ conditions: [overCapacity] }), '', 'tint']);
    assert.deepEqual(markerTintExpression(byRule, null), markerCatalogExpression(byRule, 'tint'));

    const byLayer = { type: marker(null, '/p.svg'), layers: [{ layerId: layerA, marker: marker(null, '/p.svg', true) }, { layerId: layerB, marker: marker(null, '/p.svg') }], rules: [] };
    const expr = markerTintExpression(byLayer, null);
    assert.equal(expr[0], 'match');
    assert.deepEqual(expr[1], ['to-string', ['get', 'layerId']]);
    assert.ok(expr.some(e => Array.isArray(e) && e.includes(layerA)) && expr.includes('tint'));
});

test('markerTintExpression: the Project\'s type override, then its rule overrides — a false replaces a catalog\'s true', () => {
    const tintedCatalog = { type: marker(null, '/p.svg', true), layers: [], rules: [] };
    const plainCatalog = { type: marker(null, '/p.svg'), layers: [], rules: [] };
    assert.equal(markerTintExpression(plainCatalog, { layer: { style: { iconTint: true } }, rules: [], scheme: null }), 'tint');
    assert.equal(markerTintExpression(tintedCatalog, { layer: { style: { iconTint: false } }, rules: [], scheme: null }), 'plain');
    assert.equal(markerTintExpression(tintedCatalog, { layer: { style: { iconTint: null } }, rules: [], scheme: null }), 'tint', 'null inherits');
    assert.equal(markerTintExpression(tintedCatalog, { layer: { style: { color: '#000' } }, rules: [], scheme: null }), 'tint');

    const scope = { tenantDomain: null, layers: [], rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: { iconTint: false } }] };
    const byRuleOverride = markerTintExpression(tintedCatalog, typeScopeOf(scope, POSTE));
    assert.ok(Array.isArray(byRuleOverride), 'a rule override varies it by feature');
    assert.equal(byRuleOverride[0], 'case');
    assert.ok(JSON.stringify(byRuleOverride).includes('"plain"') && byRuleOverride.at(-1) === 'tint', JSON.stringify(byRuleOverride));
});

const shapeMatch = ['match', ['var', 'shape'],
    'square', 'geoassets-marker-square', 'triangle', 'geoassets-marker-triangle', 'diamond', 'geoassets-marker-diamond',
    'star', 'geoassets-marker-star', 'cross', 'geoassets-marker-cross', ''];
const drawsIcon = ['any', ['==', ['var', 'shape'], 'icon'], ['all', ['==', ['var', 'shape'], ''], ['!=', ['var', 'icon'], '']]];

test('markerImageExpression: an untinted (constant) tint is byte for byte XD01-509\'s expression', () => {
    const shape = ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'triangle'];
    const ids = url => ({ '/a.png': 'img-a', '/b.svg': 'img-b' }[url] ?? null);
    const xd01509 = ['let', 'shape', shape, 'icon', '',
        ['case', drawsIcon, ['match', ['var', 'icon'], '/a.png', 'img-a', '/b.svg', 'img-b', ''], shapeMatch]];
    const icons = ['/a.png', '/missing.png', '/a.png', '', '/b.svg'];
    assert.equal(JSON.stringify(markerImageExpression(shape, '', ids, icons)), JSON.stringify(xd01509));
    assert.equal(JSON.stringify(markerImageExpression(shape, '', ids, icons, '')), JSON.stringify(xd01509));
    assert.equal(JSON.stringify(markerImageExpression(shape, '', ids, icons, 'plain')), JSON.stringify(xd01509));
    assert.equal(markerImageExpression('triangle', '', null, [], ''), 'geoassets-marker-triangle');
    assert.equal(markerImageExpression('', '', null, [], ''), '');
    assert.equal(markerImageExpression('', '/i.png', u => 'id:' + u, ['/i.png'], ''), 'id:/i.png');
});

test('markerImageExpression: a constant tint picks the tinted images', () => {
    const ids = lookup(['/a.svg', '/b.svg']);
    const shape = ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'icon'];
    const icon = ['case', ruleExpression({ conditions: [overCapacity] }), '', '/a.svg'];
    assert.deepEqual(markerImageExpression(shape, icon, ids, ['/a.svg', '/b.svg'], 'tint'),
        ['let', 'shape', shape, 'icon', icon, ['case', drawsIcon, ['match', ['var', 'icon'], '/a.svg', 'tint:/a.svg', '/b.svg', 'tint:/b.svg', ''], shapeMatch]]);
    assert.equal(markerImageExpression(null, '/a.svg', ids, ['/a.svg'], 'tint'), 'tint:/a.svg');
    assert.equal(markerImageExpression(null, '/a.svg', ids, ['/a.svg'], true), 'tint:/a.svg');
});

test('markerImageExpression: a tint that varies is a `tint` variable choosing the tinted or the plain icon match', () => {
    const ids = lookup(['/a.svg']);
    const tint = ['case', ruleExpression({ conditions: [overCapacity] }), 'plain', 'tint'];
    const expr = markerImageExpression('', '/a.svg', ids, ['/a.svg'], tint);
    assert.deepEqual(expr, ['let', 'shape', '', 'icon', '/a.svg', 'tint', tint,
        ['case', drawsIcon,
            ['case', ['==', ['var', 'tint'], 'tint'], ['match', ['var', 'icon'], '/a.svg', 'tint:/a.svg', ''], ['match', ['var', 'icon'], '/a.svg', 'plain:/a.svg', '']],
            shapeMatch]]);
});

test('markerImageExpression: kind \'sdf\' keeps the built-ins and tinted icons, \'plain\' only the untinted icons', () => {
    const ids = lookup(['/a.svg']);
    assert.equal(markerImageExpression('', '/a.svg', ids, ['/a.svg'], '', 'sdf'), '', 'sdf: an untinted icon is not its kind');
    assert.equal(markerImageExpression('', '/a.svg', ids, ['/a.svg'], 'tint', 'sdf'), 'tint:/a.svg');
    assert.equal(markerImageExpression('triangle', '', ids, [], '', 'sdf'), 'geoassets-marker-triangle');
    assert.equal(markerImageExpression('', '/a.svg', ids, ['/a.svg'], '', 'plain'), 'plain:/a.svg');
    assert.equal(markerImageExpression('', '/a.svg', ids, ['/a.svg'], 'tint', 'plain'), '', 'plain: a tinted icon is not its kind');
    assert.equal(markerImageExpression('triangle', '', ids, [], '', 'plain'), '', 'plain: no built-in');
    assert.equal(markerImageExpression('triangle', '/a.svg', ids, ['/a.svg'], '', 'plain'), '', 'a set shape over an icon URL draws the shape');

    const shape = ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'icon'];
    const sdf = markerImageExpression(shape, '/a.svg', ids, ['/a.svg'], '', 'sdf');
    assert.deepEqual(sdf, ['let', 'shape', shape, 'icon', '/a.svg', ['case', drawsIcon, '', shapeMatch]], 'sdf: the shapes, no plain icon');
    const plain = markerImageExpression(shape, '/a.svg', ids, ['/a.svg'], '', 'plain');
    assert.deepEqual(plain, ['let', 'shape', shape, 'icon', '/a.svg', ['case', drawsIcon, ['match', ['var', 'icon'], '/a.svg', 'plain:/a.svg', ''], '']],
        'plain: the icons, no shape');
    assert.equal(markerImageExpression(shape, '/a.svg', lookup([]), ['/a.svg'], '', 'plain'), '', 'plain with no ready icon: none at all');
    assert.ok(ids.calls.every(([, tinted]) => typeof tinted === 'boolean'), 'the lookup always learns which image it is asked for');
});

// ─── markerTintKinds ────────────────────────────────────────────────────────────────────────────────────────────────

test('markerTintKinds: only markers that draw an icon count; a type of shapes or circles needs no icon image at all', () => {
    const none = { tinted: false, plain: false };
    assert.deepEqual(markerTintKinds(null, null), none);
    assert.deepEqual(markerTintKinds({ type: marker('triangle'), layers: [], rules: [] }, null), none);
    assert.deepEqual(markerTintKinds({ type: marker('triangle', '/p.svg', true), layers: [{ layerId: layerA, marker: marker('star', null, true) }], rules: [] }, null), none,
        'a tint under a built-in shape draws no icon');
    assert.deepEqual(markerTintKinds({ type: marker('circle', '/p.svg'), layers: [], rules: [] }, null), none);
    assert.deepEqual(markerTintKinds({ type: marker('icon', null, true), layers: [], rules: [] }, null), none, 'an icon without a URL is a circle');
});

test('markerTintKinds: the catalog\'s icons — tinted, plain or both', () => {
    assert.deepEqual(markerTintKinds({ type: marker(null, '/p.svg'), layers: [], rules: [] }, null), { tinted: false, plain: true });
    assert.deepEqual(markerTintKinds({ type: marker(null, '/p.svg', false), layers: [], rules: [] }, null), { tinted: false, plain: true });
    assert.deepEqual(markerTintKinds({ type: marker('icon', '/p.svg', true), layers: [], rules: [] }, null), { tinted: true, plain: false });
    assert.deepEqual(markerTintKinds({
        type: marker('triangle'), layers: [],
        rules: [{ conditions: [overCapacity], marker: marker(null, '/r.svg') }]
    }, null), { tinted: false, plain: true }, 'a built-in type, a plain-icon rule');
    assert.deepEqual(markerTintKinds({
        type: marker(null, '/p.svg', true), layers: [{ layerId: layerA, marker: marker(null, '/l.svg') }], rules: []
    }, null), { tinted: true, plain: true }, 'a tinted type, a plain-icon layer');
    assert.deepEqual(markerTintKinds({
        type: marker(null, '/p.svg', true), layers: [], rules: [{ conditions: [overCapacity], marker: null }]
    }, null), { tinted: true, plain: false }, 'a rule without a layer: the type\'s marker');
});

test('markerTintKinds: the Project\'s type override replaces the catalog\'s tints; each rule override adds its own', () => {
    const tinted = { type: marker(null, '/p.svg', true), layers: [], rules: [] };
    const plain = { type: marker(null, '/p.svg'), layers: [], rules: [] };
    const scope = (layer, rules = []) => ({ layer: layer ? { style: layer } : null, rules: rules.map(style => ({ style })), scheme: null });
    assert.deepEqual(markerTintKinds(tinted, scope({ iconTint: false })), { tinted: false, plain: true });
    assert.deepEqual(markerTintKinds(plain, scope({ iconTint: true })), { tinted: true, plain: false });
    assert.deepEqual(markerTintKinds(tinted, scope(null, [{ iconTint: false }])), { tinted: true, plain: true });
    assert.deepEqual(markerTintKinds(plain, scope({ iconTint: true }, [{ iconTint: false }])), { tinted: true, plain: true });
    assert.deepEqual(markerTintKinds(tinted, scope({ color: '#000' })), { tinted: true, plain: false }, 'an override without a tint inherits');
});

test('markerTintKinds: an icon set by the scope over a catalog of shapes counts every marker — untinted unless a tint says so', () => {
    const shapes = { type: marker('triangle'), layers: [], rules: [] };
    assert.deepEqual(markerTintKinds(shapes, { layer: { style: { markerShape: 'icon', iconUrl: '/o.svg' } }, rules: [], scheme: null }), { tinted: false, plain: true });
    assert.deepEqual(markerTintKinds(shapes, { layer: { style: { iconUrl: '/o.svg', iconTint: true } }, rules: [], scheme: null }), { tinted: true, plain: false });
    assert.deepEqual(markerTintKinds(null, { layer: { style: { iconUrl: '/o.svg' } }, rules: [], scheme: null }), { tinted: false, plain: true },
        'no catalog markers at all');
    assert.deepEqual(markerTintKinds(null, { layer: null, rules: [{ style: { markerShape: 'icon', iconUrl: '/r.svg', iconTint: true } }], scheme: null }),
        { tinted: true, plain: false });
});

// ─── markerLayerOf (plain) ──────────────────────────────────────────────────────────────────────────────────────────

const circleLayer = (id, sourceLayer, paint = {}, extra = {}) =>
    ({ id, type: 'circle', source: 'geoassets', 'source-layer': sourceLayer, paint, ...extra });

test('markerLayerOf: a plain one is {circle}-marker-icon — the same layout, its paint only the translate (an icon keeps its colors)', () => {
    const circle = circleLayer('t-point', 't', {}, { minzoom: 10, maxzoom: 18 });
    const paint = { 'circle-color': '#f00', 'circle-stroke-color': '#0f0', 'circle-stroke-width': 2, 'circle-translate': [2, -3], 'circle-radius': 6 };
    const sdf = markerLayerOf(circle, 'img', null, paint, 45);
    const plain = markerLayerOf(circle, 'img', null, paint, 45, true);
    assert.equal(sdf.id, 't-point-marker');
    assert.equal(plain.id, 't-point-marker-icon');
    assert.deepEqual(plain.layout, sdf.layout, 'size, rotation, overlap: as the SDF layer');
    assert.deepEqual(plain.paint, { 'icon-translate': [2, -3] });
    assert.deepEqual(markerLayerOf(circle, 'img', null, { 'circle-color': '#f00' }, null, true).paint, {});
    assert.deepEqual([plain.minzoom, plain.maxzoom, plain.source, plain['source-layer']], [10, 18, 'geoassets', 't']);
    const image = ['let', 'shape', '', 'icon', ['get', 'i'], ['case', true, 'x', '']];
    assert.deepEqual(markerLayerOf(circle, image, null, {}, null, true).filter, ['!=', image, '']);
});

// ─── markerLayersOf / compileTileSetScope ───────────────────────────────────────────────────────────────────────────

const tileLayers = () => [
    { id: 'poste-fill', type: 'fill', source: 'geoassets', 'source-layer': posteId, paint: { 'fill-color': '#111' } },
    circleLayer(`${posteId}-point`, posteId, { 'circle-color': '#111', 'circle-stroke-color': '#222', 'circle-stroke-width': 1, 'circle-radius': 6 }),
    circleLayer('other-point', 'other', { 'circle-color': '#333' }),
    circleLayer(`${posteId}-aggregate`, posteId, { 'circle-color': '#111', 'circle-radius': ['interpolate', ['linear'], ['get', 'count'], 1, 4, 100, 10] }),
    { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' }
];
const circleId = `${posteId}-point`;
const typeScope = (type, layers = [], rules = []) => ({ markers: [{ assetTypeId: POSTE, type, layers, rules }] });

test('markerLayersOf: a tinted-only type — one SDF layer of tinted images, no plain icon layer, only tinted images asked for', () => {
    const ids = lookup(['/p.svg']);
    const markers = markerLayersOf(typeScope(marker(null, '/p.svg', true)), tileLayers(), '', null, ids);
    const entry = markers.get(circleId);
    assert.deepEqual(Object.keys(entry).sort(), ['circleFilter', 'layer'], 'no iconLayer key: XD01-509\'s shape');
    assert.deepEqual(entry.circleFilter, ['!', true]);
    assert.equal(entry.layer.id, `${circleId}-marker`);
    assert.equal(entry.layer.layout['icon-image'], 'tint:/p.svg');
    assert.equal(entry.layer.paint['icon-color'], '#111', 'a tinted icon takes the circle\'s color');
    assert.equal(entry.layer.paint['icon-halo-color'], '#222');
    assert.ok(ids.calls.length > 0 && ids.calls.every(([, tinted]) => tinted === true), JSON.stringify(ids.calls));
});

test('markerLayersOf: a built-in-only or an all-circle type — exactly XD01-509\'s entry, no icon ever asked for', () => {
    const ids = lookup(['/p.svg']);
    const builtIn = markerLayersOf(typeScope(marker('triangle', '/p.svg', true)), tileLayers(), '', null, ids).get(circleId);
    assert.deepEqual(Object.keys(builtIn).sort(), ['circleFilter', 'layer']);
    assert.deepEqual(builtIn.circleFilter, ['!', true]);
    assert.equal(builtIn.layer.layout['icon-image'], 'geoassets-marker-triangle');
    assert.deepEqual(builtIn, markerLayersOf(typeScope(marker('triangle')), tileLayers(), '', null, null).get(circleId), 'as without a lookup or tint');
    assert.equal(markerLayersOf(typeScope(marker('circle', '/p.svg', true)), tileLayers(), '', null, ids).size, 0);
    assert.equal(ids.calls.length, 0, 'no icon image requested');
});

test('markerLayersOf: a plain-only type — no SDF layer, the plain icon layer, only plain images asked for', () => {
    const ids = lookup(['/p.svg']);
    const entry = markerLayersOf(typeScope(marker(null, '/p.svg')), tileLayers(), '', null, ids).get(circleId);
    assert.equal(entry.layer, null);
    assert.equal(entry.iconLayer.id, `${circleId}-marker-icon`);
    assert.equal(entry.iconLayer.layout['icon-image'], 'plain:/p.svg');
    assert.deepEqual(entry.iconLayer.paint, {}, 'no color, no halo');
    assert.deepEqual(entry.circleFilter, ['!', true]);
    assert.ok(ids.calls.every(([, tinted]) => tinted === false));
});

test('markerLayersOf: a built-in type with a plain-icon rule — both layers, each the other\'s complement, the circle what neither draws', () => {
    const ids = lookup(['/r.svg']);
    const scope = typeScope(marker('triangle'), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker(null, '/r.svg') }]);
    const entry = markerLayersOf(scope, tileLayers(), '', null, ids).get(circleId);
    const sdfImage = entry.layer.layout['icon-image'];
    const plainImage = entry.iconLayer.layout['icon-image'];
    assert.ok(Array.isArray(sdfImage) && Array.isArray(plainImage));
    assert.deepEqual(entry.layer.filter, ['!=', sdfImage, '']);
    assert.deepEqual(entry.iconLayer.filter, ['!=', plainImage, '']);
    assert.deepEqual(entry.circleFilter, ['all', ['==', sdfImage, ''], ['==', plainImage, '']]);
    assert.ok(!JSON.stringify(sdfImage).includes('plain:'), 'the SDF layer never draws a plain icon');
    assert.ok(!JSON.stringify(plainImage).includes('geoassets-marker-triangle'), 'the plain layer never draws a shape');
    assert.ok(JSON.stringify(plainImage).includes('plain:/r.svg'));
    assert.equal(entry.iconLayer.paint['icon-color'], undefined);
});

test('markerLayersOf: while the plain icon loads, only the SDF layer — no empty -marker-icon layer', () => {
    const scope = typeScope(marker('triangle'), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker(null, '/r.svg') }]);
    const entry = markerLayersOf(scope, tileLayers(), '', null, lookup([])).get(circleId);
    assert.equal('iconLayer' in entry, false);
    assert.deepEqual(entry.circleFilter, ['==', entry.layer.layout['icon-image'], '']);
});

test('markerLayersOf: a tinted type with a plain-icon layer — the tinted images in -marker, the plain in -marker-icon', () => {
    const ids = lookup(['/p.svg', '/l.svg']);
    const scope = typeScope(marker(null, '/p.svg', true), [{ layerId: layerA, marker: marker(null, '/l.svg') }]);
    const entry = markerLayersOf(scope, tileLayers(), '', null, ids).get(circleId);
    assert.ok(JSON.stringify(entry.layer.layout['icon-image']).includes('tint:/p.svg'));
    assert.ok(!JSON.stringify(entry.layer.layout['icon-image']).includes('plain:'));
    assert.ok(JSON.stringify(entry.iconLayer.layout['icon-image']).includes('plain:/l.svg'));
    assert.ok(!JSON.stringify(entry.iconLayer.layout['icon-image']).includes('tint:'));
    assert.equal(entry.circleFilter[0], 'all');
});

test('compileTileSetScope: an all-circle, built-in-only or tinted-only plan has no -marker-icon layer anywhere', () => {
    const ids = lookup(['/p.svg']);
    [
        typeScope(marker('circle', '/p.svg', true)),
        typeScope(marker('triangle'), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker('star') }]),
        typeScope(marker(null, '/p.svg', true), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker('star', null, true) }])
    ].forEach((scope, i) => {
        const plan = compileTileSetScope({ tenantDomain: null, layers: [], rules: [], ...scope }, tileLayers(), '', ids);
        assert.ok(!plan.markers.some(m => m.id.endsWith(PLAIN_ICON_LAYER_SUFFIX)), `case ${i}: markers`);
        assert.ok(!plan.order.some(id => id.endsWith(PLAIN_ICON_LAYER_SUFFIX)), `case ${i}: order`);
        assert.ok(plan.markers.length <= 1);
    });
});

test('compileTileSetScope: the tinted Poste of the ticket — a type override tints its icon, rule colors reach it', () => {
    const scope = {
        tenantDomain: null,
        layers: [{ layerId: POSTE, style: { markerShape: 'icon', iconUrl: '/icons/pole.svg', iconTint: true, color: '#f00', fillColor: '#f00', offsetX: 2, rotationAngle: 30 } }],
        rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: { color: '#0f0', fillColor: '#0f0' } }],
        markers: []
    };
    const ids = lookup(['/icons/pole.svg']);
    const plan = compileTileSetScope(scope, tileLayers(), '', ids);
    assert.equal(plan.markers.length, 1);
    const layer = plan.markers[0];
    assert.equal(layer.id, `${circleId}-marker`);
    assert.equal(layer.layout['icon-image'], 'tint:/icons/pole.svg');
    assert.equal(layer.layout['icon-rotate'], 30);
    const circlePaint = plan.layers.get(circleId).paint;
    assert.deepEqual(layer.paint['icon-color'], circlePaint['circle-color'], 'each rule\'s color, as a built-in');
    assert.deepEqual(layer.paint['icon-translate'], circlePaint['circle-translate']);
    assert.deepEqual(plan.layers.get(circleId).filter, ['!', true]);
    assert.ok(ids.calls.every(([, tinted]) => tinted === true));
});

test('compileTileSetScope: a rule override untinting one rule — both layers, the icon layer right above its SDF sibling, both below the aggregates', () => {
    const scope = {
        tenantDomain: null,
        layers: [{ layerId: POSTE, style: { iconUrl: '/icons/pole.svg', iconTint: true } }],
        rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: { iconTint: false } }],
        markers: []
    };
    const plan = compileTileSetScope(scope, tileLayers(), '', lookup(['/icons/pole.svg']));
    assert.deepEqual(plan.markers.map(m => m.id), [`${circleId}-marker`, `${circleId}-marker-icon`]);
    const [sdf, plain] = plan.markers;
    const at = id => plan.order.indexOf(id);
    assert.ok(at(circleId) >= 0 && at(sdf.id) > at(circleId));
    assert.equal(at(plain.id), at(sdf.id) + 1, 'right after its sibling');
    assert.ok(at(plain.id) < at(`${posteId}-aggregate`));
    assert.deepEqual(plan.layers.get(circleId).filter,
        ['all', ['==', sdf.layout['icon-image'], ''], ['==', plain.layout['icon-image'], '']]);
    const tint = markerTintExpression(null, typeScopeOf(scope, POSTE));
    assert.deepEqual(sdf.layout['icon-image'].slice(5, 7), ['tint', tint], 'the tint varies by rule: a let variable');
});

test('compileTileSetScope: a hidden rule\'s filter reaches both marker layers and the circle', () => {
    const scope = {
        tenantDomain: null, layers: [],
        rules: [{ assetTypeId: POSTE, ruleId: 'r2', conditions: [eq('state', 'retired')], visible: false }],
        markers: typeScope(marker('triangle'), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker(null, '/r.svg') }]).markers
    };
    const plan = compileTileSetScope(scope, tileLayers(), '', lookup(['/r.svg']));
    const visibility = scopeVisibilityFilter(typeScopeOf(scope, POSTE));
    const [sdf, plain] = plan.markers;
    assert.deepEqual(sdf.filter, ['all', visibility, ['!=', sdf.layout['icon-image'], '']]);
    assert.deepEqual(plain.filter, ['all', visibility, ['!=', plain.layout['icon-image'], '']]);
    assert.deepEqual(plan.layers.get(circleId).filter,
        ['all', visibility, ['all', ['==', sdf.layout['icon-image'], ''], ['==', plain.layout['icon-image'], '']]]);
});

test('compileTileSetScope: a plain-only plan — the icon layer alone, above its circle', () => {
    const plan = compileTileSetScope({ tenantDomain: null, layers: [], rules: [], ...typeScope(marker(null, '/p.svg')) }, tileLayers(), '', lookup(['/p.svg']));
    assert.deepEqual(plan.markers.map(m => m.id), [`${circleId}-marker-icon`]);
    assert.ok(plan.order.indexOf(`${circleId}-marker-icon`) > plan.order.indexOf(circleId));
});

test('compileTileSetScope: a silo\'s plain icon layer keeps its scoped ids', () => {
    const key = 'coelba.local';
    const source = `geoassets-silo:${key}/geoassets`;
    const siloCircle = circleLayer(`geoassets-silo:${key}/${posteId}-point`, posteId, { 'circle-color': '#444' }, { source });
    const scope = { tenantDomain: key, layers: [{ layerId: POSTE, style: { iconUrl: '/p.svg', iconTint: false } }], rules: [] };
    const plan = compileTileSetScope(scope, [siloCircle], key, lookup(['/p.svg']));
    assert.deepEqual(plan.markers.map(m => m.id), [`geoassets-silo:${key}/${posteId}-point-marker-icon`]);
    assert.equal(plan.markers[0].source, source);
    assert.ok(isPlainIconLayer(plan.markers[0].id));
});

// A Project type override drawing the whole type as a built-in shape, over a catalog whose (plain) icons vary by rule: no
// feature can draw a plain icon, so — "no -marker-icon layer unless a plain icon can occur" — the plan is XD01-509's single
// -marker layer (markerTintKinds looks at the override's shape before counting the catalog's icon markers).
test('compileTileSetScope: a type override\'s built-in shape over a catalog of rule-varying plain icons adds no -marker-icon layer', () => {
    const scope = {
        tenantDomain: null, layers: [{ layerId: POSTE, style: { markerShape: 'triangle' } }], rules: [],
        markers: typeScope(marker(null, '/p.svg'), [], [{ ruleId: 'r1', conditions: [overCapacity], marker: marker(null, '/r.svg') }]).markers
    };
    const ids = lookup(['/p.svg', '/r.svg']);
    const plan = compileTileSetScope(scope, tileLayers(), '', ids);
    assert.deepEqual(plan.markers.map(m => m.id), [`${circleId}-marker`], 'every point is a triangle: one SDF layer');
});

// ─── The overlay's layers (source) ──────────────────────────────────────────────────────────────────────────────────

test('the overlay: a plain icon layer of its own (opacity only), the SDF layer and the plain one split by __markerSdf', () => {
    const source = readFileSync(MAPLIBRE_JS, 'utf8');
    const defs = source.slice(source.indexOf('function featureLayerDefinitions'), source.indexOf('function markerOverlayLayout'));
    const iconDef = defs.slice(defs.indexOf('id: FEATURE_LAYERS.markerIcon'));
    assert.match(iconDef, /marker: 'icon'/);
    assert.match(iconDef, /paint: \{ 'icon-opacity': 0\.9 \}/);
    const filter = source.slice(source.indexOf('function featureFilter'), source.indexOf('function featureFilter') + 900);
    assert.match(filter, /\['==', \['get', '__markerSdf'\], true\]/);
    assert.match(filter, /\['!=', \['get', '__markerSdf'\], true\]/);
    const images = source.slice(source.indexOf('function iconImageOptions'), source.indexOf('function iconImageOptions') + 200);
    assert.match(images, /icon\.tinted \? \{ sdf: true/);
});

// ─── Leaflet (geoassets.js): a tinted icon through the public API in a sandbox ──────────────────────────────────────

function leafletSandbox(options) {
    const created = [];
    const warnings = [];
    const fakeLayer = kind => {
        const layer = { kind, on() { return layer; }, bindTooltip() { return layer; }, addTo() { return layer; }, options: {} };
        return layer;
    };
    const element = tag => {
        const el = { tag, attrs: {}, children: [], style: {}, setAttribute(n, v) { el.attrs[n] = v; }, appendChild(c) { el.children.push(c); } };
        return el;
    };
    const L = {
        map: () => {
            const map = { setView: () => map, on() {}, removeLayer() {}, addLayer() {}, hasLayer: () => true };
            return map;
        },
        tileLayer: () => ({ addTo() { return this; } }),
        layerGroup: () => ({ addTo() { return this; }, removeLayer() {}, addLayer() {} }),
        geoJSON: (feature, opts) => {
            const [lon, lat] = feature.geometry.coordinates;
            const p = opts.pointToLayer(feature, { lat, lng: lon });
            created.push(p);
            opts.onEachFeature?.(feature, p);
            return { addTo() { return this; }, eachLayer(fn) { fn(p); }, getLayers: () => [p] };
        },
        marker: (latlng, o) => Object.assign(fakeLayer('marker'), { icon: o.icon }),
        circleMarker: (latlng, o) => Object.assign(fakeLayer('circleMarker'), { circle: o }),
        icon: o => ({ type: 'icon', ...o }),
        divIcon: o => ({ type: 'divIcon', ...o }),
        canvas: () => ({}),
        TileLayer: Object.assign(function TileLayer() {}, { extend: () => function Layer() {}, WMS: { extend: () => function Wms() {} } }),
        DomEvent: { stop() {} }
    };
    const document = {
        baseURI: PAGE,
        addEventListener() {},
        createElement: element,
        createElementNS: (_ns, tag) => element(tag)
    };
    const context = {
        L, document, URL, console: { warn: m => warnings.push(m), error() {}, log() {} },
        setTimeout, clearTimeout, requestAnimationFrame: fn => setTimeout(fn, 0), cancelAnimationFrame: clearTimeout
    };
    context.window = context;
    vm.createContext(context);
    vm.runInContext(readFileSync(LEAFLET_JS, 'utf8'), context, { filename: 'geoassets.js' });
    const api = context.GeoAssets;
    api.initializeMap('m', -12.9, -38.5, 12, 'leaflet', options);
    const draw = (id, style) => {
        created.length = 0;
        api.renderFeature('m', { type: 'Feature', id, geometry: { type: 'Point', coordinates: [-38.5, -12.9] }, properties: { assetTypeId: 'poste' } },
            null, { ...resolved({}), ...style });
        return created[0];
    };
    return { draw, warnings };
}

test('Leaflet: a tinted icon is a divIcon of a <div> filled with the fill color, the icon its mask — set through the CSSOM', () => {
    const { draw } = leafletSandbox(undefined);
    const tinted = draw('t', { iconUrl: '/icons/pole.svg', iconTint: true });
    assert.equal(tinted.kind, 'marker');
    assert.equal(tinted.icon.type, 'divIcon');
    assert.equal(tinted.icon.className, 'geoassets-marker-icon');
    assert.deepEqual([...tinted.icon.iconSize], [25, 25]);
    assert.deepEqual([...tinted.icon.iconAnchor], [12, 25], 'anchored at its bottom centre, as the plain icon');
    const div = tinted.icon.html;
    assert.equal(div.tag, 'div');
    assert.equal(div.className, 'geoassets-marker-tinted');
    assert.equal(div.style.backgroundColor, '#0f0', 'the fill color');
    assert.equal(div.style.maskImage, 'url("https://app.example.com/icons/pole.svg")', 'resolved against the page');
    assert.equal(div.style.webkitMaskImage, div.style.maskImage);
    assert.deepEqual(div.attrs, {}, 'no style attribute — never parsed');
    assert.equal('innerHTML' in div, false);
    assert.equal(div.style.transform, undefined, 'not turned without a rotation');
});

test('Leaflet: a tinted icon falls back to the stroke color, turns, and shifts as the plain icon does', () => {
    const { draw } = leafletSandbox(undefined);
    const turned = draw('r', { iconUrl: '/icons/pole.svg', iconTint: true, fillColor: '', rotation: 30, offsetX: 2, offsetY: 3 });
    const div = turned.icon.html;
    assert.equal(div.style.backgroundColor, '#f00', 'no fill color: the color');
    assert.equal(div.style.transform, 'rotate(30deg)');
    assert.equal(div.style.transformOrigin, '50% 100%');
    assert.deepEqual([...turned.icon.iconAnchor], [10, 22]);
});

test('Leaflet: untinted (false, absent or not a boolean) is the plain L.icon as before; a set shape wins over a tinted icon', () => {
    const { draw } = leafletSandbox(undefined);
    assert.equal(draw('p', { iconUrl: '/icons/pole.svg' }).icon.type, 'icon');
    assert.equal(draw('f', { iconUrl: '/icons/pole.svg', iconTint: false }).icon.type, 'icon');
    assert.equal(draw('s', { iconUrl: '/icons/pole.svg', iconTint: 'true' }).icon.type, 'icon');
    const shape = draw('t', { markerShape: 'triangle', iconUrl: '/icons/pole.svg', iconTint: true });
    assert.equal(shape.icon.html.tag, 'svg');
    assert.equal(draw('c', { markerShape: 'circle', iconUrl: '/icons/pole.svg', iconTint: true }).kind, 'circleMarker');
    assert.equal(draw('n', { markerShape: 'icon', iconTint: true }).kind, 'circleMarker', 'no URL: a circle');
});

test('Leaflet: a tinted icon obeys the origin allowlist and the cap — a refused one a circle, never set as a mask', () => {
    const { draw, warnings } = leafletSandbox({ gatewayBaseUrl: 'https://gw.example.com:8090/', iconOrigins: ['https://icons.example.net'] });
    assert.equal(draw('g', { iconUrl: 'https://gw.example.com:8090/i/pole.svg', iconTint: true }).icon.html.style.maskImage,
        'url("https://gw.example.com:8090/i/pole.svg")');
    assert.equal(draw('l', { iconUrl: 'https://icons.example.net/a.png', iconTint: true }).icon.type, 'divIcon');
    const refused = draw('u', { iconUrl: 'https://evil.example.org/a.svg', iconTint: true });
    assert.equal(refused.kind, 'circleMarker');
    assert.equal(warnings.filter(w => w.includes('https://evil.example.org')).length, 1);
    assert.equal(draw('d', { iconUrl: 'data:image/svg+xml,<svg/>', iconTint: true }).kind, 'circleMarker');
    assert.equal(draw('j', { iconUrl: 'javascript:alert(1)', iconTint: true }).kind, 'circleMarker');

    const capped = leafletSandbox(undefined);
    for (let i = 0; i < ICON_LIMITS.maxIcons; i++) assert.equal(capped.draw('i' + i, { iconUrl: `/icons/${i}.svg`, iconTint: i % 2 === 0 }).kind, 'marker');
    assert.equal(capped.draw('over', { iconUrl: '/icons/64.svg', iconTint: true }).kind, 'circleMarker', 'past the cap: a circle');
});

test('Leaflet: a URL can\'t leave the mask\'s url("…") — quotes, backslashes and line breaks are encoded', () => {
    const { draw } = leafletSandbox(undefined);
    ['/icons/a".svg', '/icons/a.svg?x=")%3Bbackground:red', '/icons/a.svg?x=\\")', '/icons/a\nb.svg?y=\r1', '/icons/a.svg#"),url("https://evil.example.org/x']
        .forEach(url => {
            const mask = draw('x', { iconUrl: url, iconTint: true }).icon.html.style.maskImage;
            assert.ok(mask.startsWith('url("https://app.example.com/') && mask.endsWith('")'), mask);
            const inner = mask.slice('url("'.length, -'")'.length);
            assert.ok(!/["\\\n\r]/.test(inner), `${JSON.stringify(url)} → ${mask}`);
        });
});
