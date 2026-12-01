// Project marker shapes (XD01-511): the pure helpers of geoassets.maplibre.js, and geoassets.js's Leaflet custom shape
// marker in a sandbox. Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.maplibre.customshapes.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import {
    MARKER_SHAPES, BUILT_IN_MARKER_SHAPES, MARKER_SHAPE_POLYGONS, MARKER_IMAGE_PREFIX, MARKER_SDF, MARKER_CUSTOM_PREFIX,
    CUSTOM_SHAPE_KEY_PREFIX, MARKER_BOTTOM_ANCHOR_OFFSET, MARKER_OUTLINE_LIMITS, MARKER_LAYER_SUFFIX, PLAIN_ICON_LAYER_SUFFIX,
    isCustomShapeKey, customShapeKey, markerShapeKeyOf, markerShapeName, effectiveMarkerShape, markerSymbolImageId,
    markerShapeDistance, markerShapeSdf, markerRingsDistance, markerOutlineSdf, markerOutlineSdfAsync, parseMarkerOutline,
    markerImageOf, markerImageExpression, markerSymbolKeys, markerAnchorOffset, markerSymbolsOf, markerLayerOf,
    markerLayersOf, compileTileSetScope, effectiveStyle, toSourceFeature, isSdfMarker, markerIconSize
} from '../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js';

const LEAFLET_JS = fileURLToPath(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url));

const eq = (attribute, value) => ({ attribute, operator: 'equals', value });
const PAGE = 'https://app.example.com/map/index.html';
const sha256 = bytes => createHash('sha256').update(bytes).digest('hex');
const alpha = (sdf, x, y) => sdf.data[(y * sdf.width + x) * 4 + 3];

const SYMBOL = '6F9619FF-8B86-D011-B42D-00C04FC964FF';
const symbolKey = CUSTOM_SHAPE_KEY_PREFIX + SYMBOL.toLowerCase();
const OTHER = '11111111-2222-3333-4444-555555555555';
const otherKey = CUSTOM_SHAPE_KEY_PREFIX + OTHER;
const VERSION = '0123456789abcdef';
const SQUARE_WITH_HOLE = 'M -1 -1 L 1 -1 L 1 1 L -1 1 Z M -0.5 -0.5 L 0.5 -0.5 L 0.5 0.5 L -0.5 0.5 Z';
const squareWithHole = [[[-1, -1], [1, -1], [1, 1], [-1, 1]], [[-0.5, -0.5], [0.5, -0.5], [0.5, 0.5], [-0.5, 0.5]]];

// ─── The pre-XD01-511 single-polygon distance (origin/develop 64237168), copied verbatim ─────────────────────────────

function oldDistanceToSegment(px, py, ax, ay, bx, by) {
    const dx = bx - ax, dy = by - ay;
    const length = dx * dx + dy * dy;
    const t = length === 0 ? 0 : Math.max(0, Math.min(1, ((px - ax) * dx + (py - ay) * dy) / length));
    const x = ax + t * dx - px, y = ay + t * dy - py;
    return Math.sqrt(x * x + y * y);
}

function oldInsidePolygon(px, py, polygon) {
    let inside = false;
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++) {
        const [xi, yi] = polygon[i], [xj, yj] = polygon[j];
        if ((yi > py) !== (yj > py) && px < (xj - xi) * (py - yi) / (yj - yi) + xi) inside = !inside;
    }
    return inside;
}

function oldMarkerShapeDistance(shape, x, y, cx, cy, radius) {
    const polygon = MARKER_SHAPE_POLYGONS[shape];
    if (!polygon) return Infinity;
    const px = (x - cx) / radius, py = (y - cy) / radius;
    let nearest = Infinity;
    for (let i = 0, j = polygon.length - 1; i < polygon.length; j = i++)
        nearest = Math.min(nearest, oldDistanceToSegment(px, py, polygon[j][0], polygon[j][1], polygon[i][0], polygon[i][1]));
    return (oldInsidePolygon(px, py, polygon) ? -nearest : nearest) * radius;
}

// ─── Built-in shapes: byte-identical to XD01-509 ─────────────────────────────────────────────────────────────────────

const GOLDEN_SDF = Object.freeze({
    square: '974a99fd4552c603e779186e5c8547a79f5641d9281ce9f3ff4dfa6a620c900c',
    triangle: '80af1e430afce295d503e46a7cf8a530f628c6515473fc327899bd17a09641f6',
    diamond: '6bf266a5aa3ec93df38cbd94c36c5511f07f241309f8df1c2666aa4ce263fedc',
    star: 'd82eef876d6b21afca0edd26e04f14d9ffcc47583a95c0a010ba3437df557b88',
    cross: '5907d6e21c2c4e4e70b1f2454e8fb2e1c876816cf62257a27dd300a5fcfa5d3b'
});

test('markerShapeSdf: every built-in shape\'s bytes hash to the golden captured from origin/develop (XD01-509)', () => {
    assert.deepEqual([...BUILT_IN_MARKER_SHAPES].sort(), Object.keys(GOLDEN_SDF).sort());
    BUILT_IN_MARKER_SHAPES.forEach(shape => {
        const sdf = markerShapeSdf(shape);
        assert.equal(sdf.width, MARKER_SDF.size);
        assert.equal(sdf.height, MARKER_SDF.size);
        assert.equal(sha256(sdf.data), GOLDEN_SDF[shape], shape);
    });
});

test('markerShapeSdf: the same bytes as the one-ring markerOutlineSdf; none for circle, icon, custom or unknown', () => {
    BUILT_IN_MARKER_SHAPES.forEach(shape =>
        assert.deepEqual(markerShapeSdf(shape).data, markerOutlineSdf([MARKER_SHAPE_POLYGONS[shape]]).data, shape));
    ['circle', 'icon', 'custom', symbolKey, 'hexagon', '', null, undefined].forEach(shape =>
        assert.equal(markerShapeSdf(shape), null, String(shape)));
});

test('markerShapeDistance: exactly the old single-polygon function on a dense grid, for every built-in shape', () => {
    BUILT_IN_MARKER_SHAPES.forEach(shape => {
        for (let y = -3; y <= 67; y += 0.75) {
            for (let x = -3; x <= 67; x += 0.75) {
                const now = markerShapeDistance(shape, x, y, 32, 32, 24);
                const before = oldMarkerShapeDistance(shape, x, y, 32, 32, 24);
                if (!Object.is(now, before)) assert.fail(`${shape} (${x}, ${y}): ${now} !== ${before}`);
            }
        }
    });
    assert.equal(markerShapeDistance('circle', 0, 0, 0, 0, 1), Infinity);
    assert.equal(markerShapeDistance('custom', 0, 0, 0, 0, 1), Infinity);
});

// ─── markerRingsDistance ─────────────────────────────────────────────────────────────────────────────────────────────

test('markerRingsDistance: even-odd — inside the ring negative, in the hole and outside positive, nearest edge of any ring', () => {
    // Unit radius around (0, 0).
    assert.equal(markerRingsDistance(squareWithHole, 0, 0, 0, 0, 1), 0.5, 'hole centre: outside, 0.5 from the inner ring');
    assert.equal(markerRingsDistance(squareWithHole, 0.75, 0, 0, 0, 1), -0.25, 'in the band: inside, 0.25 from either ring');
    assert.ok(Math.abs(markerRingsDistance(squareWithHole, 0.9, 0, 0, 0, 1) - -0.1) < 1e-12, 'nearest is the outer edge');
    assert.ok(Math.abs(markerRingsDistance(squareWithHole, 0.6, 0, 0, 0, 1) - -0.1) < 1e-12, 'nearest is the hole\'s edge');
    assert.equal(markerRingsDistance(squareWithHole, 2, 0, 0, 0, 1), 1, 'outside');
    // Scaled by the radius around a centre.
    assert.equal(markerRingsDistance(squareWithHole, 32, 32, 32, 32, 24), 12);
    assert.equal(markerRingsDistance(squareWithHole, 32 + 18, 32, 32, 32, 24), -6);
});

test('markerRingsDistance: no ring is Infinity; one ring is markerShapeDistance', () => {
    [[], null, undefined, 'M 0 0', {}].forEach(rings => assert.equal(markerRingsDistance(rings, 0, 0, 0, 0, 1), Infinity));
    for (let i = 0; i < 50; i++) {
        const x = (i * 7) % 64, y = (i * 13) % 64;
        assert.equal(markerRingsDistance([MARKER_SHAPE_POLYGONS.star], x, y, 32, 32, 24), markerShapeDistance('star', x, y, 32, 32, 24));
    }
});

test('markerRingsDistance: two disjoint rings — both inside, the gap outside', () => {
    const left = [[-1, -0.5], [-0.2, -0.5], [-0.2, 0.5], [-1, 0.5]];
    const right = [[0.2, -0.5], [1, -0.5], [1, 0.5], [0.2, 0.5]];
    assert.ok(markerRingsDistance([left, right], -0.6, 0, 0, 0, 1) < 0);
    assert.ok(markerRingsDistance([left, right], 0.6, 0, 0, 0, 1) < 0);
    assert.ok(Math.abs(markerRingsDistance([left, right], 0, 0, 0, 0, 1) - 0.2) < 1e-12);
});

// ─── markerOutlineSdf / markerOutlineSdfAsync ────────────────────────────────────────────────────────────────────────

test('markerOutlineSdf: the hole is outside (alpha below the outline\'s 0.75), the band inside; deterministic', () => {
    const sdf = markerOutlineSdf(squareWithHole);
    assert.equal(sdf.width, MARKER_SDF.size);
    assert.equal(sdf.data.length, MARKER_SDF.size * MARKER_SDF.size * 4);
    const edge = Math.round(0.75 * 255);
    const c = MARKER_SDF.size / 2;
    assert.ok(alpha(sdf, c, c) < edge, `hole centre ${alpha(sdf, c, c)}`);
    const band = c + Math.round(0.75 * MARKER_SDF.radius); // between the inner (0.5) and outer (1) ring
    assert.ok(alpha(sdf, band, c) > edge, `band ${alpha(sdf, band, c)}`);
    assert.ok(alpha(sdf, 0, 0) < edge, 'corner: outside');
    for (let i = 0; i < sdf.data.length; i += 4) assert.ok(sdf.data[i] === 255 && sdf.data[i + 1] === 255 && sdf.data[i + 2] === 255);
    assert.deepEqual(markerOutlineSdf(squareWithHole).data, sdf.data, 'deterministic');
    const filled = markerOutlineSdf([squareWithHole[0]]);
    assert.ok(alpha(filled, c, c) > edge, 'without the hole its centre is inside');
});

test('markerOutlineSdf: null without a ring', () => {
    [[], null, undefined, 'rings', {}].forEach(rings => assert.equal(markerOutlineSdf(rings), null));
});

test('markerOutlineSdfAsync: the same bytes as markerOutlineSdf — yielding between rows, or with the default yield', async () => {
    const expected = markerOutlineSdf(squareWithHole);
    let yields = 0;
    const forced = await markerOutlineSdfAsync(squareWithHole, MARKER_SDF, -1, () => { yields++; return Promise.resolve(); });
    assert.deepEqual(forced, expected);
    assert.equal(yields, MARKER_SDF.size - 1, 'a yield after every row but the last when the budget is always spent');
    assert.deepEqual(await markerOutlineSdfAsync(squareWithHole), expected);
    assert.deepEqual(await markerOutlineSdfAsync([MARKER_SHAPE_POLYGONS.cross]), markerShapeSdf('cross'));
    assert.equal(await markerOutlineSdfAsync([]), null);
    assert.equal(await markerOutlineSdfAsync(null), null);
});

// ─── parseMarkerOutline ──────────────────────────────────────────────────────────────────────────────────────────────

test('parseMarkerOutline: a normalized outline\'s rings — one, several, holes; extra whitespace tolerated', () => {
    assert.deepEqual(parseMarkerOutline('M 0 -1 L 1 1 L -1 1 Z'), [[[0, -1], [1, 1], [-1, 1]]]);
    assert.deepEqual(parseMarkerOutline(SQUARE_WITH_HOLE), squareWithHole);
    assert.deepEqual(parseMarkerOutline('  M 0.5 -.25 L 1. 1 L -1 1 Z \n M 1 1 L 2 1 L 2 2 Z '),
        [[[0.5, -0.25], [1, 1], [-1, 1]], [[1, 1], [2, 1], [2, 2]]]);
});

test('parseMarkerOutline: anything else is null', () => {
    const refused = [
        42, null, undefined, {}, '', '   ',
        'L 0 0 L 1 0 L 1 1 Z',              // missing M
        'm 0 0 l 1 0 l 1 1 z',              // lower case
        'M 0 0 L Z',                        // L without coordinates
        'M 0 0 L 1 0 L 1e3 1 Z',            // exponent
        'M 0 0 L 1 0 Z',                    // two points
        'M 0 0 L 1 0 L 1 1',                // no Z
        'M 0 0 L 1 0 L 1 1 Z 5',            // trailing number
        'M 0 0 L 1 0 L 1 1 Z X',            // trailing token
        'M 0 0 L 1 0 L NaN 1 Z',
        'M 0 0 L 1 0 L Infinity 1 Z',
        'M 0 0 L 1 0 L 1 1 C Z',
        'M 0,0 L 1,0 L 1,1 Z',
        'M 0 0 L 1 0 L 1 -- Z',
        'M 0 0 L 1 0 L 1 "><script> Z'
    ];
    refused.forEach(outline => assert.equal(parseMarkerOutline(outline), null, JSON.stringify(outline)));
});

const triangleRing = i => `M ${i} 0 L ${i + 1} 0 L ${i} 1 Z`;
const ringOf = n => 'M ' + Array.from({ length: n }, (_, k) => `${k % 97} ${Math.floor(k / 97)}`).join(' L ') + ' Z';

test('parseMarkerOutline: at most 8 rings and 2,000 points; a text of more than 64,000 characters is refused unread', () => {
    assert.equal(MARKER_OUTLINE_LIMITS.maxRings, 8);
    assert.equal(MARKER_OUTLINE_LIMITS.maxPoints, 2000);
    assert.ok(Object.isFrozen(MARKER_OUTLINE_LIMITS));
    const rings = n => Array.from({ length: n }, (_, i) => triangleRing(i)).join(' ');
    assert.equal(parseMarkerOutline(rings(8)).length, 8);
    assert.equal(parseMarkerOutline(rings(9)), null);

    assert.equal(parseMarkerOutline(ringOf(2000))[0].length, 2000);
    assert.equal(parseMarkerOutline(ringOf(2001)), null);
    const split = ringOf(1000) + ' ' + ringOf(1001);
    assert.equal(parseMarkerOutline(split), null, 'points counted over all rings');

    const padded = 'M 0 0 L 1 0 L 1 1 Z' + ' '.repeat(64000 - 'M 0 0 L 1 0 L 1 1 Z'.length);
    assert.equal(padded.length, 64000);
    assert.ok(parseMarkerOutline(padded), '64,000 characters: read');
    assert.equal(parseMarkerOutline(padded + ' '), null, '64,001: refused');
});

// ─── Constants, keys and image ids ───────────────────────────────────────────────────────────────────────────────────

test('the constants: prefixes, the frozen bottom-anchor offset, MARKER_SHAPES without custom', () => {
    assert.equal(MARKER_CUSTOM_PREFIX, 'geoassets-marker-custom-');
    assert.ok(MARKER_CUSTOM_PREFIX.startsWith(MARKER_IMAGE_PREFIX));
    assert.equal(CUSTOM_SHAPE_KEY_PREFIX, 'custom:');
    assert.deepEqual([...MARKER_BOTTOM_ANCHOR_OFFSET], [0, -12]);
    assert.ok(Object.isFrozen(MARKER_BOTTOM_ANCHOR_OFFSET));
    assert.deepEqual([...MARKER_SHAPES], ['circle', 'square', 'triangle', 'diamond', 'star', 'cross', 'icon']);
    assert.ok(!MARKER_SHAPES.includes('custom'));
});

test('isCustomShapeKey / customShapeKey: the prefix plus a lower-case trimmed id; none for blank', () => {
    assert.equal(isCustomShapeKey(symbolKey), true);
    [CUSTOM_SHAPE_KEY_PREFIX, 'custom', 'square', '', null, undefined, 42, { k: symbolKey }].forEach(v =>
        assert.equal(isCustomShapeKey(v), false, String(v)));
    assert.equal(customShapeKey(SYMBOL), symbolKey);
    assert.equal(customShapeKey(`  ${SYMBOL}  `), symbolKey);
    assert.equal(customShapeKey(SYMBOL.toLowerCase()), symbolKey);
    [null, undefined, '', '   '].forEach(v => assert.equal(customShapeKey(v), null, String(v)));
});

test('markerShapeKeyOf: built-in names and icon as they are; custom its key, without an id a circle; none undefined', () => {
    assert.equal(markerShapeKeyOf({ markerShape: 'Triangle' }), 'triangle');
    assert.equal(markerShapeKeyOf({ markerShape: 'icon' }), 'icon');
    assert.equal(markerShapeKeyOf({ markerShape: 'circle' }), 'circle');
    assert.equal(markerShapeKeyOf({ markerShape: 'custom', markerSymbolId: SYMBOL }), symbolKey);
    assert.equal(markerShapeKeyOf({ markerShape: 'CUSTOM', markerSymbolId: SYMBOL }), symbolKey);
    assert.equal(markerShapeKeyOf({ markerShape: 'custom' }), 'circle');
    assert.equal(markerShapeKeyOf({ markerShape: 'custom', markerSymbolId: ' ' }), 'circle');
    assert.equal(markerShapeKeyOf({ markerSymbolId: SYMBOL }), undefined, 'an id without custom sets nothing');
    assert.equal(markerShapeKeyOf({}), undefined);
    assert.equal(markerShapeKeyOf(null), undefined);
    assert.equal(markerShapeKeyOf({ markerShape: 'hexagon' }), undefined);
});

test('markerShapeName reads custom; effectiveMarkerShape keeps a key and reads custom with or without an icon', () => {
    assert.equal(markerShapeName('CUSTOM'), 'custom');
    assert.equal(markerShapeName(' custom '), 'custom');
    assert.equal(markerShapeName(symbolKey), null, 'a key is not a name');
    assert.equal(effectiveMarkerShape(symbolKey, null), symbolKey);
    assert.equal(effectiveMarkerShape(symbolKey, '/p.svg'), symbolKey);
    assert.equal(effectiveMarkerShape('custom', '/p.svg'), 'custom');
});

test('markerSymbolImageId: the prefix plus lower-case hex of 1–32 digits; null for anything else; one id per version', () => {
    assert.equal(markerSymbolImageId(VERSION), MARKER_CUSTOM_PREFIX + VERSION);
    assert.equal(markerSymbolImageId('a'.repeat(32)), MARKER_CUSTOM_PREFIX + 'a'.repeat(32));
    ['ABCDEF0123456789', 'xyz', '', 'a'.repeat(33), '01 23', '0123456789abcdeg', null, undefined, 42, { v: VERSION }].forEach(v =>
        assert.equal(markerSymbolImageId(v), null, String(v)));
    assert.notEqual(markerSymbolImageId('0000000000000001'), markerSymbolImageId('0000000000000002'));
});

// ─── Images and expressions ──────────────────────────────────────────────────────────────────────────────────────────

const imageOf = version => MARKER_CUSTOM_PREFIX + version;

test('markerImageOf: a key\'s ready image from `symbols`, else \'\' (a circle); built-ins unchanged', () => {
    const symbols = new Map([[symbolKey, imageOf(VERSION)]]);
    assert.equal(markerImageOf(symbolKey, null, null, '', symbols), imageOf(VERSION));
    assert.equal(markerImageOf(symbolKey, '/p.svg', null, '', symbols), imageOf(VERSION), 'a shape wins over an icon');
    assert.equal(markerImageOf(otherKey, null, null, '', symbols), '');
    assert.equal(markerImageOf(symbolKey, null, null, ''), '', 'no symbols');
    assert.equal(markerImageOf(symbolKey, null, null, '', new Map([[symbolKey, '']])), '');
    assert.equal(markerImageOf('triangle', null, null, '', symbols), 'geoassets-marker-triangle');
    assert.equal(markerImageOf('custom', null, null, '', symbols), '', 'a bare custom is no image');
});

test('markerImageExpression: a constant key its image; a varying shape matches each key to its image; plain never', () => {
    const symbols = new Map([[symbolKey, imageOf(VERSION)], [otherKey, imageOf('ff')], ['custom:none', '']]);
    assert.equal(markerImageExpression(symbolKey, '', null, [], '', null, symbols), imageOf(VERSION));
    assert.equal(markerImageExpression(symbolKey, '', null, [], '', 'sdf', symbols), imageOf(VERSION));
    assert.equal(markerImageExpression(symbolKey, '', null, [], '', 'plain', symbols), '');

    const shape = ['case', ['==', ['get', 'x'], 1], symbolKey, 'triangle'];
    const expr = markerImageExpression(shape, '', null, [], '', null, symbols);
    assert.equal(expr[0], 'let');
    const match = expr[expr.length - 1][3];
    assert.equal(match[0], 'match');
    const pairs = new Map();
    for (let i = 2; i < match.length - 1; i += 2) pairs.set(match[i], match[i + 1]);
    assert.equal(pairs.get(symbolKey), imageOf(VERSION));
    assert.equal(pairs.get(otherKey), imageOf('ff'));
    assert.equal(pairs.has('custom:none'), false, 'a key without an image is left to the fallback');
    assert.equal(pairs.get('triangle'), 'geoassets-marker-triangle');
    assert.equal(match[match.length - 1], '');

    const without = markerImageExpression(shape, '', null, [], '', null, null);
    assert.ok(!JSON.stringify(without).includes(MARKER_CUSTOM_PREFIX));
    assert.deepEqual(markerImageExpression(shape, '', null, [], '', null, new Map()), without, 'an empty Map is no symbols');
    const plain = markerImageExpression(shape, ['get', 'i'], u => 'plain:' + u, ['/p.svg'], '', 'plain', symbols);
    assert.ok(!JSON.stringify(plain).includes(MARKER_CUSTOM_PREFIX), 'the plain layer never draws a Project shape');
});

test('markerSymbolKeys: the keys of the type override and its rules, once each, only custom ones', () => {
    const typeScope = {
        layer: { style: { markerShape: 'custom', markerSymbolId: SYMBOL } },
        rules: [
            { style: { markerShape: 'custom', markerSymbolId: SYMBOL.toLowerCase() } },
            { style: { markerShape: 'custom', markerSymbolId: OTHER } },
            { style: { markerShape: 'triangle', markerSymbolId: OTHER } },
            { style: { markerShape: 'custom' } },
            { style: null },
            null
        ]
    };
    assert.deepEqual(markerSymbolKeys(typeScope), [symbolKey, otherKey]);
    assert.deepEqual(markerSymbolKeys({ layer: null, rules: [] }), []);
    assert.deepEqual(markerSymbolKeys(null), []);
});

test('markerAnchorOffset: none without bottom keys; a constant in them the offset (a copy); an expression a match', () => {
    assert.equal(markerAnchorOffset(symbolKey, []), undefined);
    assert.equal(markerAnchorOffset(symbolKey, null), undefined);
    assert.equal(markerAnchorOffset(symbolKey, [null, '']), undefined);
    const constant = markerAnchorOffset(symbolKey, [symbolKey]);
    assert.deepEqual(constant, [0, -12]);
    assert.notEqual(constant, MARKER_BOTTOM_ANCHOR_OFFSET, 'a copy');
    assert.ok(!Object.isFrozen(constant));
    assert.equal(markerAnchorOffset('triangle', [symbolKey]), undefined);
    const shape = ['case', ['==', ['get', 'x'], 1], symbolKey, 'triangle'];
    assert.deepEqual(markerAnchorOffset(shape, [symbolKey, otherKey]),
        ['let', 'shape', shape, ['match', ['var', 'shape'], [symbolKey, otherKey], ['literal', [0, -12]], ['literal', [0, 0]]]]);
});

test('markerSymbolsOf: the payload\'s shapes by key, the first of an id kept, unreadable entries dropped', () => {
    const a = { id: SYMBOL, version: VERSION, outline: SQUARE_WITH_HOLE, anchor: 'bottom' };
    const dupe = { id: SYMBOL.toLowerCase(), version: 'ff', outline: SQUARE_WITH_HOLE, anchor: null };
    const symbols = markerSymbolsOf({
        tileSets: [],
        markerSymbols: [
            a, dupe,
            { id: OTHER, version: 'NOTHEX', outline: SQUARE_WITH_HOLE },
            { id: OTHER, version: VERSION, outline: '   ' },
            { id: '', version: VERSION, outline: SQUARE_WITH_HOLE },
            { version: VERSION, outline: SQUARE_WITH_HOLE },
            null
        ]
    });
    assert.deepEqual([...symbols.keys()], [symbolKey]);
    assert.equal(symbols.get(symbolKey), a, 'the first wins');
    [null, undefined, {}, { markerSymbols: 'x' }, { markerSymbols: {} }, 42].forEach(payload =>
        assert.equal(markerSymbolsOf(payload).size, 0, JSON.stringify(payload)));
});

test('markerLayerOf: an offset becomes icon-offset; without one the layer is as before', () => {
    const circle = { id: 'c', type: 'circle', source: 'geoassets', 'source-layer': 't', paint: { 'circle-radius': 6 } };
    const before = markerLayerOf(circle, 'img', null, circle.paint, null);
    assert.equal('icon-offset' in before.layout, false);
    assert.deepEqual(markerLayerOf(circle, 'img', null, circle.paint, null, false, undefined), before);
    assert.deepEqual(markerLayerOf(circle, 'img', null, circle.paint, null, false, null), before);
    const offset = markerLayerOf(circle, 'img', null, circle.paint, null, false, [0, -12]);
    assert.deepEqual(offset.layout['icon-offset'], [0, -12]);
    assert.deepEqual({ ...offset, layout: { ...offset.layout, 'icon-offset': undefined } },
        { ...before, layout: { ...before.layout, 'icon-offset': undefined } }, 'nothing else changes');
});

// ─── markerLayersOf / compileTileSetScope ────────────────────────────────────────────────────────────────────────────

const POSTE = 'E3B0C442-98FC-1C14-9AFB-F4C8996FB924';
const posteId = POSTE.toLowerCase();
const overCapacity = eq('occupancyClass', 'OverCapacity');
const circleLayer = (id, sourceLayer, paint = {}, extra = {}) =>
    ({ id, type: 'circle', source: 'geoassets', 'source-layer': sourceLayer, paint, ...extra });
const tileLayers = () => [
    { id: 'poste-fill', type: 'fill', source: 'geoassets', 'source-layer': posteId, paint: { 'fill-color': '#111' } },
    circleLayer(`${posteId}-point`, posteId, { 'circle-color': '#111', 'circle-stroke-color': '#222', 'circle-stroke-width': 1, 'circle-radius': 6 }),
    circleLayer('other-point', 'other', { 'circle-color': '#333' }),
    circleLayer(`${posteId}-aggregate`, posteId, { 'circle-color': '#111', 'circle-radius': 4 }),
    { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' }
];
const circleId = `${posteId}-point`;
const customStyle = (id, extra = {}) => ({ markerShape: 'custom', markerSymbolId: id, ...extra });
const symbolsFor = entries => {
    const calls = [];
    const fn = key => {
        calls.push(key);
        return entries[key] ?? null;
    };
    fn.calls = calls;
    return fn;
};

test('compileTileSetScope: the recloser Poste — a custom type override and rule draw from the -marker SDF layer', () => {
    const scope = {
        tenantDomain: null,
        layers: [{ layerId: POSTE, style: customStyle(SYMBOL, { color: '#f00', fillColor: '#f00', offsetX: 2, rotationAngle: 30 }) }],
        rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: customStyle(OTHER, { color: '#0f0', fillColor: '#0f0' }) }],
        markers: []
    };
    const symbolOf = symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: null }, [otherKey]: { id: imageOf('ff'), anchor: null } });
    const plan = compileTileSetScope(scope, tileLayers(), '', null, symbolOf);
    assert.deepEqual(plan.markers.map(m => m.id), [`${circleId}${MARKER_LAYER_SUFFIX}`]);
    const layer = plan.markers[0];
    const image = JSON.stringify(layer.layout['icon-image']);
    assert.ok(image.includes(imageOf(VERSION)), image);
    assert.ok(image.includes(imageOf('ff')), image);
    assert.equal(layer.layout['icon-offset'], undefined, 'centred shapes: no icon-offset');
    assert.ok(layer.paint['icon-color'] !== undefined, 'an SDF layer takes the circle\'s (rule) colors');
    assert.ok(!plan.markers.some(m => m.id.endsWith(PLAIN_ICON_LAYER_SUFFIX)));
    assert.deepEqual([...new Set(symbolOf.calls)].sort(), [otherKey, symbolKey].sort());
    const circle = plan.layers.get(circleId);
    assert.ok(circle && circle.filter, 'the circle layer leaves out what the marker draws');
});

test('markerLayersOf: a constant custom shape its image; a bottom-anchored one the icon-offset', () => {
    const scope = { layers: [{ layerId: POSTE, style: customStyle(SYMBOL) }], rules: [], markers: [] };
    const centred = markerLayersOf(scope, tileLayers(), '', null, null, symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: null } }));
    const entry = centred.get(circleId);
    assert.equal(entry.layer.id, `${circleId}-marker`);
    assert.equal(entry.layer.layout['icon-image'], imageOf(VERSION));
    assert.deepEqual(entry.circleFilter, ['!', true]);
    assert.equal('icon-offset' in entry.layer.layout, false);
    assert.deepEqual([...centred.keys()], [circleId], 'other types untouched');

    const bottom = markerLayersOf(scope, tileLayers(), '', null, null, symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: 'bottom' } }));
    assert.deepEqual(bottom.get(circleId).layer.layout['icon-offset'], [0, -12]);
});

test('markerLayersOf: a bottom-anchored shape on one rule only — the offset varies with the shape', () => {
    const scope = {
        layers: [{ layerId: POSTE, style: { markerShape: 'triangle' } }],
        rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: customStyle(SYMBOL) }],
        markers: []
    };
    const entry = markerLayersOf(scope, tileLayers(), '', null, null, symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: 'bottom' } })).get(circleId);
    const offset = entry.layer.layout['icon-offset'];
    assert.equal(offset[0], 'let');
    assert.deepEqual(offset[3], ['match', ['var', 'shape'], [symbolKey], ['literal', [0, -12]], ['literal', [0, 0]]]);
});

test('markerLayersOf: a shape whose image isn\'t ready, or missing, is a circle — no marker layer when nothing else draws', () => {
    const scope = { layers: [{ layerId: POSTE, style: customStyle(SYMBOL) }], rules: [], markers: [] };
    assert.equal(markerLayersOf(scope, tileLayers(), '', null, null, symbolsFor({})).size, 0);
    assert.equal(markerLayersOf(scope, tileLayers(), '', null, null, null).size, 0);
    assert.equal(markerLayersOf(scope, tileLayers(), '', null, null, () => ({ id: '' })).size, 0);
    const noId = { layers: [{ layerId: POSTE, style: { markerShape: 'custom' } }], rules: [], markers: [] };
    assert.equal(markerLayersOf(noId, tileLayers(), '', null, null, symbolsFor({ [symbolKey]: { id: imageOf(VERSION) } })).size, 0,
        'custom without an id is a circle');
    const plan = compileTileSetScope({ tenantDomain: null, ...scope }, tileLayers(), '', null, symbolsFor({}));
    assert.deepEqual(plan.markers, []);
});

test('compileTileSetScope: a plan without Project shapes is identical with or without symbolOf', () => {
    const scopes = [
        { tenantDomain: null, layers: [{ layerId: POSTE, style: { markerShape: 'triangle', color: '#f00' } }], rules: [], markers: [] },
        {
            tenantDomain: null,
            layers: [{ layerId: POSTE, style: { markerShape: 'star', offsetX: 3 } }],
            rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: { markerShape: 'cross', color: '#0f0' } }],
            markers: [{ assetTypeId: POSTE, type: { shape: 'square', iconUrl: null, tint: null }, layers: [], rules: [] }]
        },
        { tenantDomain: null, layers: [], rules: [], markers: [] }
    ];
    scopes.forEach((scope, i) => {
        const symbolOf = symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: 'bottom' } });
        const without = compileTileSetScope(scope, tileLayers(), '');
        assert.deepEqual(compileTileSetScope(scope, tileLayers(), '', null, null), without, `case ${i}: null`);
        assert.deepEqual(compileTileSetScope(scope, tileLayers(), '', null, symbolOf), without, `case ${i}: a symbolOf`);
        assert.equal(symbolOf.calls.length, 0, `case ${i}: never asked`);
    });
});

test('compileTileSetScope: a silo tile set draws the same Project shape (a library usable by every tenant)', () => {
    const key = 'cemar.local';
    const silo = [
        { ...circleLayer(`geoassets-silo:${key}/${posteId}-point`, posteId, { 'circle-color': '#111', 'circle-radius': 6 }), source: `geoassets-silo:${key}/geoassets` }
    ];
    const scope = { tenantDomain: key, layers: [{ layerId: POSTE, style: customStyle(SYMBOL) }], rules: [], markers: [] };
    const plan = compileTileSetScope(scope, silo, key, null, symbolsFor({ [symbolKey]: { id: imageOf(VERSION), anchor: null } }));
    assert.equal(plan.markers.length, 1);
    assert.equal(plan.markers[0].id, `geoassets-silo:${key}/${posteId}-point-marker`);
    assert.equal(plan.markers[0].layout['icon-image'], imageOf(VERSION), 'the same image id as on the kernel\'s tiles');
});

// ─── effectiveStyle / toSourceFeature (the overlay) ──────────────────────────────────────────────────────────────────

const resolved = extra => ({ color: '#f00', weight: 2, radius: 6, fillColor: '#0f0', fillOpacity: 0.5, dashArray: null, iconUrl: null, ...extra });
const point = { id: 7, geometry: { type: 'Point', coordinates: [-38.5, -12.9] }, properties: { assetTypeId: 'poste' } };

test('effectiveStyle: a Project shape keeps its outline, version and anchor; without them it is a circle', () => {
    const style = effectiveStyle(point, {}, resolved({ markerShape: 'Custom', markerOutline: SQUARE_WITH_HOLE, markerSymbolVersion: VERSION, markerAnchor: 'bottom' }));
    assert.equal(style.markerShape, 'custom');
    assert.equal(style.markerOutline, SQUARE_WITH_HOLE);
    assert.equal(style.markerSymbolVersion, VERSION);
    assert.equal(style.markerAnchor, 'bottom');
    assert.equal(effectiveStyle(point, {}, resolved({ markerShape: 'custom', markerOutline: SQUARE_WITH_HOLE, markerSymbolVersion: VERSION, markerAnchor: 'top' })).markerAnchor, null);

    [
        { markerShape: 'custom', markerSymbolVersion: VERSION },
        { markerShape: 'custom', markerOutline: '  ', markerSymbolVersion: VERSION },
        { markerShape: 'custom', markerOutline: SQUARE_WITH_HOLE },
        { markerShape: 'custom', markerOutline: SQUARE_WITH_HOLE, markerSymbolVersion: 'NOT-HEX' }
    ].forEach(extra => {
        const s = effectiveStyle(point, {}, resolved(extra));
        assert.equal(s.markerShape, 'circle', JSON.stringify(extra));
        assert.equal('markerOutline' in s || 'markerSymbolVersion' in s || 'markerAnchor' in s, false, JSON.stringify(extra));
    });
    const builtIn = effectiveStyle(point, {}, resolved({ markerShape: 'triangle', markerOutline: SQUARE_WITH_HOLE, markerSymbolVersion: VERSION }));
    assert.equal(builtIn.markerShape, 'triangle');
    assert.equal('markerOutline' in builtIn, false, 'only a Project shape carries an outline');
});

test('isSdfMarker: a Project shape is an SDF image', () => {
    assert.equal(isSdfMarker({ markerShape: 'custom' }), true);
    assert.equal(isSdfMarker({ markerShape: symbolKey }), true);
});

test('toSourceFeature: a bottom-anchored Project shape is moved up by MARKER_BOTTOM_ANCHOR_OFFSET, its offset added in icon units', () => {
    const style = effectiveStyle(point, {}, resolved({ markerShape: 'custom', markerOutline: SQUARE_WITH_HOLE, markerSymbolVersion: VERSION, markerAnchor: 'bottom' }));
    const image = () => imageOf(VERSION);
    const feature = toSourceFeature(point, style, image);
    assert.equal(feature.properties.__marker, imageOf(VERSION));
    assert.equal(feature.properties.__markerSdf, true);
    assert.deepEqual(feature.properties.__iconOffset, [0, -12]);

    const size = markerIconSize(6);
    const shifted = toSourceFeature(point, { ...style, offsetX: 4, offsetY: -2 }, image);
    assert.deepEqual(shifted.properties.__iconOffset, [4 / size, -2 / size - 12]);

    const centred = toSourceFeature(point, { ...style, markerAnchor: null }, image);
    assert.equal('__iconOffset' in centred.properties, false, 'centred, no offset: none');
    const noImage = toSourceFeature(point, style, () => '');
    assert.equal('__marker' in noImage.properties || '__iconOffset' in noImage.properties, false, 'not ready: a circle');
    assert.equal('__marker' in toSourceFeature(point, style).properties, false, 'the default image function has no Project shape');
});

// ─── Leaflet (geoassets.js): a Project shape through the public API in a sandbox ─────────────────────────────────────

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

const custom = extra => ({ markerShape: 'custom', markerOutline: SQUARE_WITH_HOLE, radius: 6, weight: 2, ...extra });

test('Leaflet: a Project shape is a divIcon of an <svg> element with one even-odd <path> of its rings at the radius', () => {
    const { draw } = leafletSandbox(undefined);
    const shape = draw('c', custom());
    assert.equal(shape.kind, 'marker');
    assert.equal(shape.icon.type, 'divIcon');
    assert.equal(shape.icon.className, 'geoassets-marker-icon');
    const size = Math.ceil(2 * 6 + 2 * 2 + 2);
    const c = size / 2;
    assert.deepEqual([...shape.icon.iconSize], [size, size]);
    assert.deepEqual([...shape.icon.iconAnchor], [c, c], 'centred');
    const svg = shape.icon.html;
    assert.equal(svg.tag, 'svg');
    assert.equal('innerHTML' in svg, false, 'built as elements, never parsed');
    assert.equal(svg.attrs.viewBox, `0 0 ${size} ${size}`);
    assert.equal(svg.children.length, 1);
    const path = svg.children[0];
    assert.equal(path.tag, 'path');
    assert.equal(path.attrs['fill-rule'], 'evenodd');
    assert.equal(path.attrs.d,
        'M 3.00 3.00 L 15.00 3.00 L 15.00 15.00 L 3.00 15.00 Z M 6.00 6.00 L 12.00 6.00 L 12.00 12.00 L 6.00 12.00 Z');
    assert.equal(path.attrs.fill, '#0f0', 'the fill color');
    assert.equal(path.attrs.stroke, '#f00', 'the color');
    assert.equal(path.attrs['stroke-width'], '2');
    assert.equal(path.attrs.transform, undefined, 'not turned without a rotation');
});

test('Leaflet: a bottom-anchored Project shape sits on its box\'s bottom, turns about it, and shifts by its offset', () => {
    const { draw } = leafletSandbox(undefined);
    const size = Math.ceil(2 * 6 + 2 * 2 + 2);
    const c = size / 2;
    const bottom = draw('b', custom({ markerAnchor: 'bottom', rotation: 30 }));
    assert.deepEqual([...bottom.icon.iconAnchor], [c, c + 6]);
    assert.equal(bottom.icon.html.children[0].attrs.transform, `rotate(30 ${c} ${c + 6})`);
    const shifted = draw('s', custom({ offsetX: 2, offsetY: 3, rotation: 45 }));
    assert.deepEqual([...shifted.icon.iconAnchor], [c - 2, c - 3]);
    assert.equal(shifted.icon.html.children[0].attrs.transform, `rotate(45 ${c} ${c})`);
});

test('Leaflet: an unreadable outline is a circle; markup in it never reaches the page', () => {
    const { draw } = leafletSandbox(undefined);
    ['<script>alert(1)</script>', 'M 0 0 Z', 'M 0 0 L 1 0 Z', '', null, 'M 0 0 L 1 0 L 1 "><script>alert(1)</script> Z',
        'M 0 0 L 1 0 L 1 1e3 Z'].forEach(outline =>
        assert.equal(draw('x', custom({ markerOutline: outline })).kind, 'circleMarker', JSON.stringify(outline)));
    const drawn = draw('ok', custom());
    assert.match(drawn.icon.html.children[0].attrs.d, /^[MLZ0-9. -]+$/, 'path data of numbers only');
    assert.equal(draw('t', { markerShape: 'triangle', markerOutline: SQUARE_WITH_HOLE }).icon.html.children[0].tag, 'polygon',
        'a built-in shape ignores an outline');
});
