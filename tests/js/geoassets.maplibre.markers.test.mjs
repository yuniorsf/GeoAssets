// Point marker shapes (XD01-509): the pure helpers of geoassets.maplibre.js. Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.maplibre.markers.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';
import {
    MARKER_SHAPES, BUILT_IN_MARKER_SHAPES, MARKER_IMAGE_PREFIX, MARKER_ICON_PREFIX, MARKER_SDF, MARKER_BASE_RADIUS,
    ICON_LIMITS, MARKER_SHAPE_POLYGONS, markerShapeName, effectiveMarkerShape, markerImageId, iconImageId, iconOriginOf,
    normalizeOrigin, iconOriginsFor, isIconOriginAllowed, markerShapeDistance, markerShapeSdf, iconCanvasOf, svgSizeOf,
    isSvgIcon, typeMarkersOf, markerCatalogExpression, markerExpressions, markerImageOf, markerImageExpression,
    markerIconUrls, markerIconSize, markerLayerOf, markerLayersOf, compileTileSetScope, effectiveStyle, toSourceFeature,
    FEATURE_LAYERS, ruleExpression, typeScopeOf, classExpression, scopeVisibilityFilter
} from '../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js';

const MAPLIBRE_JS = fileURLToPath(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js', import.meta.url));
const LEAFLET_JS = fileURLToPath(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url));

const eq = (attribute, value) => ({ attribute, operator: 'equals', value });
const marker = (shape, iconUrl = null) => ({ shape, iconUrl });
const PAGE = 'https://app.example.com/map/index.html';
const close = (actual, expected, message) => assert.ok(Math.abs(actual - expected) < 1e-9, `${message ?? ''} ${actual} ≈ ${expected}`);

// ─── Constants ──────────────────────────────────────────────────────────────────────────────────────────────────────

test('MARKER_SHAPES lists every shape as C# MarkerShapes.All does, in the picker\'s order; the built-ins are all but circle and icon', () => {
    assert.deepEqual([...MARKER_SHAPES], ['circle', 'square', 'triangle', 'diamond', 'star', 'cross', 'icon']);
    assert.deepEqual([...BUILT_IN_MARKER_SHAPES], ['square', 'triangle', 'diamond', 'star', 'cross']);
    assert.ok(Object.isFrozen(MARKER_SHAPES) && Object.isFrozen(BUILT_IN_MARKER_SHAPES));
});

test('image ids: built-in shapes under MARKER_IMAGE_PREFIX, icons under MARKER_ICON_PREFIX (itself under the first, so styleimagemissing sees both)', () => {
    assert.equal(MARKER_IMAGE_PREFIX, 'geoassets-marker-');
    assert.equal(MARKER_ICON_PREFIX, 'geoassets-marker-icon-');
    assert.ok(MARKER_ICON_PREFIX.startsWith(MARKER_IMAGE_PREFIX));
});

test('the SDF spec: 64 px at pixel ratio 2, a 24 px radius — a 12 logical px base radius', () => {
    assert.deepEqual({ ...MARKER_SDF }, { size: 64, pixelRatio: 2, radius: 24 });
    assert.equal(MARKER_BASE_RADIUS, 12);
    assert.deepEqual({ ...ICON_LIMITS }, { maxBytes: 512 * 1024, maxIcons: 64, maxPixels: 128 });
    assert.ok(Object.isFrozen(MARKER_SDF) && Object.isFrozen(ICON_LIMITS));
});

test('MARKER_SHAPE_POLYGONS: one outline per built-in shape, every vertex within the unit square — the SDF image holds it and its halo', () => {
    assert.deepEqual(Object.keys(MARKER_SHAPE_POLYGONS).sort(), [...BUILT_IN_MARKER_SHAPES].sort());
    const margin = (MARKER_SDF.size / 2 - MARKER_SDF.radius) / MARKER_SDF.radius;
    Object.entries(MARKER_SHAPE_POLYGONS).forEach(([name, polygon]) => {
        assert.ok(polygon.length >= 3, name);
        polygon.forEach(([x, y]) => assert.ok(Math.max(Math.abs(x), Math.abs(y)) <= 1, `${name} ${x},${y}`));
    });
    assert.ok(margin * MARKER_SDF.radius >= 6, 'room for the 6 px halo around the outline');
    assert.deepEqual(MARKER_SHAPE_POLYGONS.triangle[0], [0, -1], 'the triangle points up (y down)');
    assert.deepEqual(MARKER_SHAPE_POLYGONS.star[0], [0, -1], 'the star points up');
    assert.equal(MARKER_SHAPE_POLYGONS.star.length, 10);
    MARKER_SHAPE_POLYGONS.star.forEach(([x, y], i) => assert.ok(Math.abs(Math.hypot(x, y) - (i % 2 === 0 ? 1 : 0.45)) < 1e-3, `star vertex ${i}`));
    assert.equal(MARKER_SHAPE_POLYGONS.cross.length, 12);
});

test('FEATURE_LAYERS has the overlay\'s marker layer; STATE_PAINT has symbol paint (icon color, halo, opacity)', () => {
    assert.equal(FEATURE_LAYERS.marker, 'geoassets-features-marker');
    assert.equal(FEATURE_LAYERS.point, 'geoassets-features-point');
    assert.notEqual(FEATURE_LAYERS.marker, FEATURE_LAYERS.point);
    const source = readFileSync(MAPLIBRE_JS, 'utf8');
    const statePaint = source.slice(source.indexOf('const STATE_PAINT'), source.indexOf('const PAINT_DEFAULTS'));
    const symbol = statePaint.slice(statePaint.indexOf('symbol:'));
    assert.ok(statePaint.includes('symbol:'), 'STATE_PAINT.symbol');
    ['icon-color', 'icon-halo-color', 'icon-opacity', 'icon-halo-width'].forEach(p => assert.ok(symbol.includes(`'${p}'`), p));
});

// ─── Names and the effective shape ──────────────────────────────────────────────────────────────────────────────────

test('markerShapeName: a shape in any case and with blanks, else null', () => {
    assert.equal(markerShapeName('triangle'), 'triangle');
    assert.equal(markerShapeName('  STAR '), 'star');
    assert.equal(markerShapeName('Icon'), 'icon');
    assert.equal(markerShapeName('hexagon'), null);
    assert.equal(markerShapeName(''), null);
    assert.equal(markerShapeName(null), null);
    assert.equal(markerShapeName(undefined), null);
    assert.equal(markerShapeName(2), null, 'an enum number is not a name');
});

test('effectiveMarkerShape: the C# MarkerShapes.Effective matrix', () => {
    const url = 'https://app.example.com/i.png';
    assert.equal(effectiveMarkerShape(null, null), 'circle', 'nothing set: a circle');
    assert.equal(effectiveMarkerShape(null, url), 'icon', 'an icon URL alone draws the icon (as it always did)');
    assert.equal(effectiveMarkerShape('', '  '), 'circle', 'a blank URL is none');
    assert.equal(effectiveMarkerShape('icon', null), 'circle', 'icon without a URL: a circle');
    assert.equal(effectiveMarkerShape('icon', url), 'icon');
    assert.equal(effectiveMarkerShape('circle', url), 'circle', 'a set shape wins over the URL');
    BUILT_IN_MARKER_SHAPES.forEach(s => {
        assert.equal(effectiveMarkerShape(s, null), s);
        assert.equal(effectiveMarkerShape(s, url), s, `${s} wins over the URL`);
    });
    assert.equal(effectiveMarkerShape('Diamond', null), 'diamond');
    assert.equal(effectiveMarkerShape('bogus', url), 'icon', 'an unknown shape is none');
    assert.equal(effectiveMarkerShape('bogus', null), 'circle');
});

test('markerImageId: the built-in shapes\' image ids only', () => {
    BUILT_IN_MARKER_SHAPES.forEach(s => assert.equal(markerImageId(s), MARKER_IMAGE_PREFIX + s));
    assert.equal(markerImageId('CROSS'), 'geoassets-marker-cross');
    assert.equal(markerImageId('circle'), null);
    assert.equal(markerImageId('icon'), null);
    assert.equal(markerImageId('bogus'), null);
    assert.equal(markerImageId(null), null);
});

test('iconImageId: stable per URL, distinct across URLs, the prefix + an 8-digit hash + the length', () => {
    const a = 'https://app.example.com/icons/pole.svg', b = 'https://app.example.com/icons/pole.png';
    assert.equal(iconImageId(a), iconImageId(a));
    assert.equal(iconImageId(a), iconImageId(String(a)));
    assert.notEqual(iconImageId(a), iconImageId(b));
    assert.match(iconImageId(a), /^geoassets-marker-icon-[0-9a-f]{8}-[0-9a-z]+$/);
    assert.ok(iconImageId(a).endsWith('-' + a.length.toString(36)));
    assert.equal(iconImageId(''), MARKER_ICON_PREFIX + '811c9dc5-0', 'FNV-1a\'s offset basis for the empty string');
    assert.equal(markerImageId(iconImageId(a)), null, 'an icon id is not a shape name');
});

// ─── Icon origins ───────────────────────────────────────────────────────────────────────────────────────────────────

test('iconOriginOf: an http(s) URL resolved against the page, else null (never requested)', () => {
    assert.deepEqual(iconOriginOf('/icons/pole.png', PAGE), { href: 'https://app.example.com/icons/pole.png', origin: 'https://app.example.com' });
    assert.deepEqual(iconOriginOf('icons/pole.png', PAGE), { href: 'https://app.example.com/map/icons/pole.png', origin: 'https://app.example.com' });
    assert.deepEqual(iconOriginOf(' https://GW.example.com:8090/a.svg ', PAGE), { href: 'https://gw.example.com:8090/a.svg', origin: 'https://gw.example.com:8090' });
    assert.deepEqual(iconOriginOf('//cdn.example.net/a.png', PAGE), { href: 'https://cdn.example.net/a.png', origin: 'https://cdn.example.net' });
    assert.equal(iconOriginOf('data:image/svg+xml,<svg/>', PAGE), null);
    assert.equal(iconOriginOf('javascript:alert(1)', PAGE), null);
    assert.equal(iconOriginOf('blob:https://app.example.com/1', PAGE), null);
    assert.equal(iconOriginOf('ftp://x.example.com/a.png', PAGE), null);
    assert.equal(iconOriginOf('', PAGE), null);
    assert.equal(iconOriginOf('   ', PAGE), null);
    assert.equal(iconOriginOf(null, PAGE), null);
    assert.equal(iconOriginOf('/a.png', undefined), null, 'a relative URL without a base');
    assert.equal(iconOriginOf('http://[bad', PAGE), null);
});

test('normalizeOrigin: exactly scheme://host[:port], lower case, default port dropped — anything else null', () => {
    assert.equal(normalizeOrigin('https://Icons.Example.com'), 'https://icons.example.com');
    assert.equal(normalizeOrigin('https://icons.example.com/'), 'https://icons.example.com', 'a bare trailing slash is the root');
    assert.equal(normalizeOrigin(' https://icons.example.com '), 'https://icons.example.com');
    assert.equal(normalizeOrigin('https://icons.example.com:443'), 'https://icons.example.com');
    assert.equal(normalizeOrigin('http://icons.example.com:80'), 'http://icons.example.com');
    assert.equal(normalizeOrigin('https://icons.example.com:8443'), 'https://icons.example.com:8443');
    assert.equal(normalizeOrigin('http://localhost:5000'), 'http://localhost:5000');
    assert.equal(normalizeOrigin('https://icons.example.com/path'), null, 'a path');
    assert.equal(normalizeOrigin('https://icons.example.com/?q=1'), null, 'a query');
    assert.equal(normalizeOrigin('https://icons.example.com/#x'), null, 'a fragment');
    assert.equal(normalizeOrigin('https://user:pw@icons.example.com'), null, 'userinfo');
    assert.equal(normalizeOrigin('https://user@icons.example.com'), null, 'a user name');
    assert.equal(normalizeOrigin('*'), null, 'a wildcard');
    assert.equal(normalizeOrigin('https://*.example.com'), null, 'a wildcard host');
    assert.equal(normalizeOrigin('ftp://icons.example.com'), null);
    assert.equal(normalizeOrigin('icons.example.com'), null, 'no scheme');
    assert.equal(normalizeOrigin('https://a.example.com,https://b.example.com'), null, 'a list is not an origin');
    assert.equal(normalizeOrigin(''), null);
    assert.equal(normalizeOrigin(null), null);
    assert.equal(normalizeOrigin(42), null);
});

test('iconOriginsFor: the page\'s, the gateway\'s (any path) and each listed origin that is exactly one', () => {
    const allowed = iconOriginsFor(PAGE, 'https://gw.example.com:8090/api/', [
        'https://icons.example.net', 'https://ICONS.example.org:443/', 'https://bad.example.com/path', '*', '', null
    ]);
    assert.deepEqual([...allowed].sort(), [
        'https://app.example.com', 'https://gw.example.com:8090', 'https://icons.example.net', 'https://icons.example.org'
    ]);
    assert.deepEqual([...iconOriginsFor(PAGE, null, null)], ['https://app.example.com']);
    assert.deepEqual([...iconOriginsFor(PAGE, '/gateway', undefined)], ['https://app.example.com'], 'a relative gateway is the page\'s');
    assert.deepEqual([...iconOriginsFor('https://app.example.com/', 'https://app.example.com', ['https://app.example.com'])],
        ['https://app.example.com'], 'no duplicates');
});

test('isIconOriginAllowed: exactly an allowed origin — no subdomain, no other port or scheme, nothing without an origin', () => {
    const allowed = iconOriginsFor(PAGE, 'https://gw.example.com', ['https://icons.example.net']);
    assert.equal(isIconOriginAllowed('https://app.example.com', allowed), true, 'the page');
    assert.equal(isIconOriginAllowed('https://gw.example.com', allowed), true, 'the gateway');
    assert.equal(isIconOriginAllowed('https://icons.example.net', allowed), true, 'listed');
    assert.equal(isIconOriginAllowed('https://evil.example.org', allowed), false, 'unlisted');
    assert.equal(isIconOriginAllowed('https://cdn.icons.example.net', allowed), false, 'a subdomain');
    assert.equal(isIconOriginAllowed('http://icons.example.net', allowed), false, 'another scheme');
    assert.equal(isIconOriginAllowed('https://icons.example.net:8443', allowed), false, 'another port');
    assert.equal(isIconOriginAllowed(null, allowed), false);
    assert.equal(isIconOriginAllowed('', allowed), false);
    assert.equal(isIconOriginAllowed('https://app.example.com', null), false);
    const unlisted = iconOriginOf('https://evil.example.org/x.png', PAGE);
    assert.equal(isIconOriginAllowed(unlisted.origin, allowed), false, 'an unlisted icon is never requested');
    const relative = iconOriginOf('/icons/a.svg', PAGE);
    assert.equal(isIconOriginAllowed(relative.origin, allowed), true, 'a relative icon is the page\'s');
});

// ─── SDF images ─────────────────────────────────────────────────────────────────────────────────────────────────────

test('markerShapeDistance: negative inside, positive outside, ~0 on the outline, Infinity for no built-in shape', () => {
    BUILT_IN_MARKER_SHAPES.forEach(s => {
        assert.ok(markerShapeDistance(s, 0, 0, 0, 0, 10) < 0, `${s}: its centre is inside`);
        assert.ok(markerShapeDistance(s, 30, 30, 0, 0, 10) > 0, `${s}: far away is outside`);
    });
    close(markerShapeDistance('triangle', 0, -10, 0, 0, 10), 0, 'the triangle\'s apex');
    close(markerShapeDistance('square', 8, 0, 0, 0, 10), 0, 'the square\'s edge');
    close(markerShapeDistance('square', 0, 0, 0, 0, 10), -8);
    close(markerShapeDistance('square', 12, 0, 0, 0, 10), 4, 'scaled by the radius');
    close(markerShapeDistance('square', 112, 100, 100, 100, 10), 4, 'around the centre');
    assert.equal(markerShapeDistance('circle', 0, 0, 0, 0, 10), Infinity);
    assert.equal(markerShapeDistance('icon', 0, 0, 0, 0, 10), Infinity);
});

const alphaAt = (sdf, x, y) => sdf.data[(y * sdf.width + x) * 4 + 3];

test('markerShapeSdf: a 64 px white RGBA image, the alpha its distance field — deterministic', () => {
    BUILT_IN_MARKER_SHAPES.forEach(s => {
        const sdf = markerShapeSdf(s);
        assert.equal(sdf.width, 64);
        assert.equal(sdf.height, 64);
        assert.ok(sdf.data instanceof Uint8Array);
        assert.equal(sdf.data.length, 64 * 64 * 4);
        for (let i = 0; i < sdf.data.length; i += 4) {
            if (sdf.data[i] !== 255 || sdf.data[i + 1] !== 255 || sdf.data[i + 2] !== 255) assert.fail(`${s}: pixel ${i / 4} isn't white`);
        }
        assert.deepEqual(markerShapeSdf(s).data, sdf.data, `${s}: the same image every time`);
        assert.equal(alphaAt(sdf, 32, 32), 255, `${s}: inside is opaque`);
        assert.equal(alphaAt(sdf, 0, 0), 0, `${s}: the corner is outside`);
        assert.equal(alphaAt(sdf, 63, 63), 0);
    });
    assert.deepEqual(markerShapeSdf('Star').data, markerShapeSdf('star').data, 'any case');
});

test('markerShapeSdf: the alpha is 0.75 at the outline and falls 1/8 per pixel outward', () => {
    const sdf = markerShapeSdf('square');
    // The square's right edge is at 32 + 0.8 × 24 = 51.2 px; pixel 51's centre is 0.3 px outside it.
    assert.equal(alphaAt(sdf, 51, 32), Math.round((0.75 - 0.3 / 8) * 255));
    assert.equal(alphaAt(sdf, 52, 32), Math.round((0.75 - 1.3 / 8) * 255));
    for (let x = 33; x < 63; x++) assert.ok(alphaAt(sdf, x + 1, 32) <= alphaAt(sdf, x, 32), `monotone outward at ${x}`);
    assert.equal(alphaAt(sdf, 63, 32), 0, 'past the 6 px halo');
});

test('markerShapeSdf: the shapes differ where their outlines do', () => {
    // (48, 48): inside the square (|x|, |y| < 0.8), outside the diamond (|x| + |y| > 1).
    assert.equal(alphaAt(markerShapeSdf('square'), 48, 48), 255);
    assert.equal(alphaAt(markerShapeSdf('diamond'), 48, 48), 0);
    // The triangle's apex is up: above the centre near the top is inside, the top corners outside.
    const triangle = markerShapeSdf('triangle');
    assert.ok(alphaAt(triangle, 32, 12) > 191);
    assert.equal(alphaAt(triangle, 12, 12), 0);
    // The cross: its arms in, the gaps between them out.
    const cross = markerShapeSdf('cross');
    assert.equal(alphaAt(cross, 32, 12), 255);
    assert.equal(alphaAt(cross, 12, 12), 0);
    const shapes = BUILT_IN_MARKER_SHAPES.map(s => Buffer.from(markerShapeSdf(s).data).toString('base64'));
    assert.equal(new Set(shapes).size, shapes.length, 'every shape its own image');
});

test('markerShapeSdf: null for anything that isn\'t a built-in shape; a custom spec sizes it', () => {
    assert.equal(markerShapeSdf('circle'), null);
    assert.equal(markerShapeSdf('icon'), null);
    assert.equal(markerShapeSdf('bogus'), null);
    assert.equal(markerShapeSdf(null), null);
    const small = markerShapeSdf('square', { size: 16, pixelRatio: 1, radius: 6 });
    assert.equal(small.width, 16);
    assert.equal(small.data.length, 16 * 16 * 4);
});

// ─── Icons ──────────────────────────────────────────────────────────────────────────────────────────────────────────

test('iconCanvasOf: 2 × the base radius at twice the device pixel ratio — sharp at 2×, capped at 128 px', () => {
    assert.deepEqual(iconCanvasOf(32, 32, 1), { size: 48, pixelRatio: 2, x: 0, y: 0, w: 48, h: 48 });
    assert.deepEqual(iconCanvasOf(32, 32, 2), { size: 96, pixelRatio: 4, x: 0, y: 0, w: 96, h: 96 }, 'at 2×');
    const capped = iconCanvasOf(512, 512, 4);
    assert.equal(capped.size, ICON_LIMITS.maxPixels);
    close(capped.pixelRatio, 128 / 24);
    assert.equal(iconCanvasOf(512, 512, 3).size, 128, '144 capped');
    assert.deepEqual(iconCanvasOf(32, 32, 0), iconCanvasOf(32, 32, 1), 'no ratio: 1');
    assert.deepEqual(iconCanvasOf(32, 32, Number.NaN), iconCanvasOf(32, 32, 1));
    assert.deepEqual(iconCanvasOf(32, 32, undefined), iconCanvasOf(32, 32, 1));
});

test('iconCanvasOf: the image fitted and centred, its aspect kept; null without a size', () => {
    assert.deepEqual(iconCanvasOf(200, 100, 1), { size: 48, pixelRatio: 2, x: 0, y: 12, w: 48, h: 24 });
    assert.deepEqual(iconCanvasOf(10, 30, 2), { size: 96, pixelRatio: 4, x: 32, y: 0, w: 32, h: 96 });
    assert.equal(iconCanvasOf(1, 1000, 1).w, 1, 'never narrower than a pixel');
    assert.equal(iconCanvasOf(0, 10, 1), null);
    assert.equal(iconCanvasOf(10, -1, 1), null);
    assert.equal(iconCanvasOf(undefined, 10, 1), null);
    assert.equal(iconCanvasOf(Number.NaN, 10, 1), null);
});

const attrs = values => name => values[name];

test('svgSizeOf: width and height (plain or px), else the viewBox\'s, else null — read from attributes only', () => {
    assert.deepEqual(svgSizeOf(attrs({ width: '24', height: '32px' })), { width: 24, height: 32 });
    assert.deepEqual(svgSizeOf(attrs({ width: ' 1.5PX ', height: '.5' })), { width: 1.5, height: 0.5 });
    assert.deepEqual(svgSizeOf(attrs({ width: '100%', height: '100%', viewBox: '0 0 48 24' })), { width: 48, height: 24 }, 'percent: the viewBox');
    assert.deepEqual(svgSizeOf(attrs({ width: '2em', height: '2em', viewBox: '0 0 16 16' })), { width: 16, height: 16 }, 'ems: the viewBox');
    assert.deepEqual(svgSizeOf(attrs({ viewBox: '0,0,10,20' })), { width: 10, height: 20 }, 'commas');
    assert.deepEqual(svgSizeOf(attrs({ viewBox: '  -5 -5   10\t20 ' })), { width: 10, height: 20 });
    assert.deepEqual(svgSizeOf(attrs({ width: '24', viewBox: '0 0 8 8' })), { width: 8, height: 8 }, 'a width alone: the viewBox');
    assert.deepEqual(svgSizeOf(attrs({ width: '0', height: '5', viewBox: '0 0 8 8' })), { width: 8, height: 8 });
    assert.equal(svgSizeOf(attrs({ width: '24' })), null);
    assert.equal(svgSizeOf(attrs({ viewBox: '0 0 0 10' })), null);
    assert.equal(svgSizeOf(attrs({ viewBox: '0 0 10' })), null);
    assert.equal(svgSizeOf(attrs({ viewBox: 'a b c d' })), null);
    assert.equal(svgSizeOf(attrs({})), null);
    assert.equal(svgSizeOf(() => null), null);
});

test('isSvgIcon: by its content type, else its URL\'s extension', () => {
    assert.equal(isSvgIcon('image/svg+xml', 'https://a.example.com/i'), true);
    assert.equal(isSvgIcon('Image/SVG+XML; charset=utf-8', 'https://a.example.com/i.png'), true);
    assert.equal(isSvgIcon('image/png', 'https://a.example.com/i.png'), false);
    assert.equal(isSvgIcon('', 'https://a.example.com/I.SVG?v=1'), true, 'the extension, query ignored');
    assert.equal(isSvgIcon(null, 'https://a.example.com/i.svg#x'), true);
    assert.equal(isSvgIcon(null, 'https://a.example.com/svg/i.png'), false);
    assert.equal(isSvgIcon(undefined, 'not a url'), false);
});

// ─── Catalog markers and expressions ────────────────────────────────────────────────────────────────────────────────

const POSTE = 'E3B0C442-98FC-1C14-9AFB-F4C8996FB924';
const posteId = POSTE.toLowerCase();
const overCapacity = eq('occupancyClass', 'OverCapacity');
const layerA = '0f1e2d3c-0000-0000-0000-00000000000a', layerB = '0f1e2d3c-0000-0000-0000-00000000000b';

test('typeMarkersOf: the type\'s entry of the scope\'s markers, ignoring case; else null', () => {
    const entry = { assetTypeId: posteId, type: marker('triangle'), layers: [], rules: [] };
    const scope = { markers: [null, { assetTypeId: 'other', type: marker('star'), layers: [], rules: [] }, entry] };
    assert.equal(typeMarkersOf(scope, POSTE), entry);
    assert.equal(typeMarkersOf(scope, 'missing'), null);
    assert.equal(typeMarkersOf({}, POSTE), null);
    assert.equal(typeMarkersOf(null, POSTE), null);
});

test('markerCatalogExpression: none is \'\'; a type alone, or rules all like it, is a constant', () => {
    assert.equal(markerCatalogExpression(null, 'shape'), '');
    assert.equal(markerCatalogExpression({ type: marker(null), layers: [], rules: [] }, 'shape'), '');
    assert.equal(markerCatalogExpression({ type: marker('Triangle', ' '), layers: [], rules: [] }, 'shape'), 'triangle');
    assert.equal(markerCatalogExpression({ type: marker('Triangle', ' '), layers: [], rules: [] }, 'icon'), '', 'a blank URL is none');
    assert.equal(markerCatalogExpression({ type: marker(null, '/p.png'), layers: [], rules: [] }, 'icon'), '/p.png');
    const sameRules = { type: marker('triangle'), layers: [], rules: [{ conditions: [overCapacity], marker: marker('triangle') }, { conditions: [], marker: null }] };
    assert.equal(markerCatalogExpression(sameRules, 'shape'), 'triangle', 'a rule whose layer is gone has the type\'s');
});

test('markerCatalogExpression: rules that differ are a case in their order, the type\'s as fallback', () => {
    const typeMarkers = {
        type: marker('triangle'), layers: [],
        rules: [{ conditions: [overCapacity], marker: marker('star') }, { conditions: [eq('a', 'x')], marker: null }, null]
    };
    assert.deepEqual(markerCatalogExpression(typeMarkers, 'shape'),
        ['case', ruleExpression(typeMarkers.rules[0]), 'star', ruleExpression(typeMarkers.rules[1]), 'triangle', 'triangle']);
    assert.equal(markerCatalogExpression(typeMarkers, 'icon'), '');
});

test('markerCatalogExpression: a feature\'s own layer wins — a match on its layerId (lower case) over the rules', () => {
    const typeMarkers = {
        type: marker('triangle'),
        layers: [
            { layerId: layerA.toUpperCase(), marker: marker('diamond') },
            { layerId: layerB, marker: marker('triangle') },
            { layerId: '', marker: marker('cross') },
            null
        ],
        rules: []
    };
    assert.deepEqual(markerCatalogExpression(typeMarkers, 'shape'),
        ['match', ['to-string', ['get', 'layerId']], [layerA], 'diamond', [layerB], 'triangle', 'triangle']);
    const allAlike = { type: marker('triangle'), layers: [{ layerId: layerB, marker: marker('triangle') }], rules: [] };
    assert.equal(markerCatalogExpression(allAlike, 'shape'), 'triangle', 'one layer value equal to the fallback: a constant');
    const withRules = { type: marker(null), layers: [{ layerId: layerA, marker: marker('square') }], rules: [{ conditions: [overCapacity], marker: marker('star') }] };
    assert.deepEqual(markerCatalogExpression(withRules, 'shape'),
        ['match', ['to-string', ['get', 'layerId']], [layerA], 'square', ['case', ruleExpression(withRules.rules[0]), 'star', '']]);
});

test('markerExpressions: the catalog\'s, then the Project\'s type override, then its rule overrides — shape and icon apart', () => {
    const catalog = { type: marker('square', 'https://app.example.com/a.png'), layers: [], rules: [] };
    assert.deepEqual(markerExpressions(catalog, null), { shape: 'square', icon: 'https://app.example.com/a.png' });
    assert.deepEqual(markerExpressions(null, null), { shape: '', icon: '' });

    const typeScope = { layer: { style: { markerShape: 'Triangle' } }, rules: [], scheme: null };
    assert.deepEqual(markerExpressions(catalog, typeScope), { shape: 'triangle', icon: 'https://app.example.com/a.png' });

    const rules = [{ conditions: [overCapacity], style: { markerShape: 'star', iconUrl: '/b.svg' } }];
    const both = markerExpressions(null, { layer: { style: { markerShape: 'triangle' } }, rules, scheme: null });
    assert.deepEqual(both.shape, ['case', ruleExpression(rules[0]), 'star', 'triangle']);
    assert.deepEqual(both.icon, ['case', ruleExpression(rules[0]), '/b.svg', '']);
    assert.deepEqual(markerExpressions(catalog, { layer: { style: { markerShape: 'circle' } }, rules: [], scheme: null }).shape, 'circle',
        'an explicit circle override replaces the catalog\'s shape');
});

test('markerImageOf: a built-in\'s image, an icon\'s ready image, else \'\' (a circle)', () => {
    const ids = url => (url === '/ready.png' ? 'icon-ready' : null);
    assert.equal(markerImageOf('triangle', null, null), 'geoassets-marker-triangle');
    assert.equal(markerImageOf('star', '/ready.png', ids), 'geoassets-marker-star', 'a set shape wins over the URL');
    assert.equal(markerImageOf('circle', '/ready.png', ids), '');
    assert.equal(markerImageOf(null, null, ids), '');
    assert.equal(markerImageOf('', '/ready.png', ids), 'icon-ready', 'a URL alone is an icon');
    assert.equal(markerImageOf('icon', '/ready.png', ids), 'icon-ready');
    assert.equal(markerImageOf('icon', '/loading.png', ids), '', 'not ready: a circle for now');
    assert.equal(markerImageOf('icon', '/ready.png', null), '', 'no icon lookup: a circle');
    assert.equal(markerImageOf('icon', '', ids), '', 'icon without a URL: a circle');
});

test('markerImageExpression: constants give a constant image id', () => {
    assert.equal(markerImageExpression('triangle', '', null, []), 'geoassets-marker-triangle');
    assert.equal(markerImageExpression('', '', null, []), '');
    assert.equal(markerImageExpression('', '/i.png', u => 'id:' + u, ['/i.png']), 'id:/i.png');
});

test('markerImageExpression: an expression is a let over shape and icon — built-ins by match, ready icons by match, else \'\'', () => {
    const shape = ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'triangle'];
    const ids = url => ({ '/a.png': 'img-a', '/b.svg': 'img-b' }[url] ?? null);
    const expr = markerImageExpression(shape, '', ids, ['/a.png', '/missing.png', '/a.png', '', '/b.svg']);
    const shapeMatch = ['match', ['var', 'shape'],
        'square', 'geoassets-marker-square', 'triangle', 'geoassets-marker-triangle', 'diamond', 'geoassets-marker-diamond',
        'star', 'geoassets-marker-star', 'cross', 'geoassets-marker-cross', ''];
    const drawsIcon = ['any', ['==', ['var', 'shape'], 'icon'], ['all', ['==', ['var', 'shape'], ''], ['!=', ['var', 'icon'], '']]];
    assert.deepEqual(expr, ['let', 'shape', shape, 'icon', '',
        ['case', drawsIcon, ['match', ['var', 'icon'], '/a.png', 'img-a', '/b.svg', 'img-b', ''], shapeMatch]],
        'each ready URL once; a URL without an image is left out');

    const noIcons = markerImageExpression(shape, '', null, ['/a.png']);
    assert.deepEqual(noIcons, ['let', 'shape', shape, 'icon', '', ['case', drawsIcon, '', shapeMatch]], 'no ready icon: \'\'');
    const iconExpr = ['case', true, '/a.png', ''];
    assert.equal(markerImageExpression('', iconExpr, ids, ['/a.png'])[0], 'let', 'an icon expression too');
});

test('markerIconUrls: every distinct non-blank URL of the catalog and the scope', () => {
    const typeMarkers = {
        type: marker(null, '/t.png'),
        layers: [{ layerId: layerA, marker: marker(null, '/l.png') }, { layerId: layerB, marker: marker(null, '/t.png') }, null],
        rules: [{ conditions: [], marker: marker(null, ' ') }, { conditions: [], marker: null }, { conditions: [], marker: marker(null, '/r.png') }]
    };
    const typeScope = { layer: { style: { iconUrl: '/o.png' } }, rules: [{ style: { iconUrl: '/ro.png' } }, { style: null }, null], scheme: null };
    assert.deepEqual(markerIconUrls(typeMarkers, typeScope), ['/t.png', '/l.png', '/r.png', '/o.png', '/ro.png']);
    assert.deepEqual(markerIconUrls(null, null), []);
});

test('markerIconSize: a radius over the base radius; a zoom curve maps per stop, another zoom expression or none is the default radius; data-driven divides', () => {
    assert.equal(markerIconSize(12), 1);
    assert.equal(markerIconSize(6), 0.5);
    close(markerIconSize(undefined), 5 / 12);
    close(markerIconSize(null), 5 / 12);
    assert.deepEqual(markerIconSize(['interpolate', ['linear'], ['zoom'], 0, 2, 10, 8]), ['interpolate', ['linear'], ['zoom'], 0, 2 / 12, 10, 8 / 12]);
    close(markerIconSize(['step', ['zoom'], 2, 10, 8]), 5 / 12);
    const data = ['case', ['==', ['get', 'a'], 'x'], 4, 8];
    assert.deepEqual(markerIconSize(data), ['/', data, 12]);
});

const circleLayer = (id, sourceLayer, paint = {}, extra = {}) =>
    ({ id, type: 'circle', source: 'geoassets', 'source-layer': sourceLayer, paint, ...extra });

test('markerLayerOf: a symbol layer beside its circle — same source, source-layer and zooms; paint from the circle\'s', () => {
    const circle = circleLayer('t-point', 't', {}, { minzoom: 10, maxzoom: 18, filter: ['==', ['geometry-type'], 'Point'] });
    const paint = { 'circle-color': '#f00', 'circle-stroke-color': '#0f0', 'circle-stroke-width': 2, 'circle-translate': [2, -3], 'circle-radius': 6, 'circle-opacity': 0.4 };
    const layer = markerLayerOf(circle, 'geoassets-marker-triangle', circle.filter, paint, 45);
    assert.deepEqual(layer, {
        id: 't-point-marker', type: 'symbol', source: 'geoassets', 'source-layer': 't',
        filter: circle.filter,
        layout: { 'icon-image': 'geoassets-marker-triangle', 'icon-size': 0.5, 'icon-allow-overlap': true, 'icon-ignore-placement': true, 'icon-rotate': 45 },
        paint: { 'icon-color': '#f00', 'icon-halo-color': '#0f0', 'icon-halo-width': 2, 'icon-translate': [2, -3] },
        minzoom: 10, maxzoom: 18
    });
});

test('markerLayerOf: no filter key without one; an image expression filters out \'\'; no rotation at 0 or none', () => {
    const circle = circleLayer('t-point', 't');
    const plain = markerLayerOf(circle, 'geoassets-marker-star', null, null, undefined);
    assert.equal('filter' in plain, false);
    assert.equal('icon-rotate' in plain.layout, false);
    assert.deepEqual(plain.paint, {});
    close(plain.layout['icon-size'], 5 / 12, 'the spec\'s default radius');
    assert.equal('minzoom' in plain || 'maxzoom' in plain, false);
    assert.equal('icon-rotate' in markerLayerOf(circle, 'x', null, {}, 0).layout, false);

    const image = ['let', 'shape', ['get', 's'], 'icon', '', ['case', false, '', 'x']];
    assert.deepEqual(markerLayerOf(circle, image, null, {}, null).filter, ['!=', image, '']);
    const own = ['==', ['get', 'k'], 1];
    assert.deepEqual(markerLayerOf(circle, image, own, {}, null).filter, ['all', own, ['!=', image, '']]);
    const rotation = ['case', ['has', 'r'], ['to-number', ['get', 'r'], 0], 0];
    assert.deepEqual(markerLayerOf(circle, 'x', null, {}, rotation).layout['icon-rotate'], rotation);
});

const tileLayers = () => [
    { id: 'poste-fill', type: 'fill', source: 'geoassets', 'source-layer': posteId, paint: { 'fill-color': '#111' } },
    circleLayer(`${posteId}-point`, posteId, { 'circle-color': '#111', 'circle-stroke-color': '#222', 'circle-stroke-width': 1, 'circle-radius': 6 }),
    circleLayer('other-point', 'other', { 'circle-color': '#333' }),
    circleLayer(`${posteId}-aggregate`, posteId, { 'circle-color': '#111', 'circle-radius': ['interpolate', ['linear'], ['get', 'count'], 1, 4, 100, 10] }),
    { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' },
    circleLayer('pack-point', posteId, {}, { source: 'geoassets-source-mvt-pack' })
];

test('markerLayersOf: only the vector source\'s circle layers (no aggregate) some marker draws otherwise', () => {
    assert.equal(markerLayersOf(null, tileLayers(), '', null, null).size, 0);
    const scope = { layers: [], rules: [], markers: [{ assetTypeId: POSTE, type: marker('triangle'), layers: [], rules: [] }] };
    const markers = markerLayersOf(scope, tileLayers(), '', null, null);
    assert.deepEqual([...markers.keys()], [`${posteId}-point`]);
    const entry = markers.get(`${posteId}-point`);
    assert.deepEqual(entry.circleFilter, ['!', true], 'a constant marker leaves the circle layer nothing');
    assert.equal(entry.layer.id, `${posteId}-point-marker`);
    assert.equal(entry.layer.layout['icon-image'], 'geoassets-marker-triangle');
    assert.equal(entry.layer.paint['icon-color'], '#111', 'the circle\'s own paint without a scopedPaint');
    assert.equal(markerLayersOf(scope, tileLayers(), 'coelba.local', null, null).size, 0, 'not the kernel\'s layers for a silo');
});

test('markerLayersOf: an all-circle catalog, or an icon not ready yet, draws no marker', () => {
    // As C# sends a catalog: each layer's and rule's marker already laid over the type's (MarkerShapes.Of / IconOf).
    const circles = { markers: [{ assetTypeId: POSTE, type: marker('circle', '/p.png'), layers: [{ layerId: layerA, marker: marker('circle', '/p.png') }],
        rules: [{ conditions: [overCapacity], marker: marker('circle', '/p.png') }] }] };
    assert.equal(markerLayersOf(circles, tileLayers(), '', null, null).size, 0);
    const icon = { markers: [{ assetTypeId: POSTE, type: marker(null, '/p.png'), layers: [], rules: [] }] };
    assert.equal(markerLayersOf(icon, tileLayers(), '', null, () => null).size, 0, 'loading: still a circle');
    const ready = markerLayersOf(icon, tileLayers(), '', null, url => (url === '/p.png' ? 'icon-p' : null));
    assert.equal(ready.get(`${posteId}-point`).iconLayer.layout['icon-image'], 'icon-p', 'a plain icon: its own -marker-icon layer (XD01-510)');
});

const siloKey = 'coelba.local';
const siloSource = `geoassets-silo:${siloKey}/geoassets`;
const siloLayers = () => [
    circleLayer(`geoassets-silo:${siloKey}/${posteId}-point`, posteId, { 'circle-color': '#444' }, { source: siloSource })
];

test('markerLayersOf: a silo\'s tile set draws its own markers under its scoped ids', () => {
    const scope = { tenantDomain: siloKey, layers: [{ layerId: POSTE, style: { markerShape: 'diamond' } }], rules: [] };
    const markers = markerLayersOf(scope, siloLayers(), siloKey, null, null);
    const entry = markers.get(`geoassets-silo:${siloKey}/${posteId}-point`);
    assert.equal(entry.layer.id, `geoassets-silo:${siloKey}/${posteId}-point-marker`);
    assert.equal(entry.layer.source, siloSource);
    assert.equal(entry.layer.layout['icon-image'], 'geoassets-marker-diamond');
});

// ─── compileTileSetScope ────────────────────────────────────────────────────────────────────────────────────────────

const planShape = plan => ({
    hiddenTypes: [...plan.hiddenTypes], layers: [...plan.layers.entries()], order: plan.order,
    unselectable: plan.unselectable === null, labels: plan.labels, markers: plan.markers
});

test('compileTileSetScope: no marker anywhere — no marker layers, the plan exactly what it was without markers', () => {
    const base = {
        tenantDomain: null,
        layers: [{ layerId: POSTE, style: { color: '#f00', offsetX: 2 }, sortOrder: 2 }],
        rules: [{ assetTypeId: POSTE, conditions: [overCapacity], style: { color: '#0f0' }, visible: false }]
    };
    const withoutMarkers = compileTileSetScope(base, tileLayers(), '');
    const allCircles = compileTileSetScope({
        ...base,
        markers: [{ assetTypeId: POSTE, type: marker('circle'), layers: [{ layerId: layerA, marker: marker('circle') }],
            rules: [{ conditions: [overCapacity], marker: marker('circle') }, { conditions: [], marker: null }] }]
    }, tileLayers(), '', () => 'never');
    assert.deepEqual(allCircles.markers, []);
    assert.deepEqual(planShape(allCircles), planShape(withoutMarkers));
    assert.deepEqual(withoutMarkers.markers, [], 'today\'s scopes draw no marker');
    const circleEntry = withoutMarkers.layers.get(`${posteId}-point`);
    assert.deepEqual(circleEntry.filter, scopeVisibilityFilter(typeScopeOf(base, POSTE)), 'the circle filter is only the scope\'s');
    assert.ok(!withoutMarkers.order.some(id => id.endsWith('-marker')));
    assert.deepEqual(compileTileSetScope(null, tileLayers(), '').markers, []);
});

// The ticket's acceptance scope: Poste drawn as a triangle by the Project's type override, its OverCapacity rule as a star.
const acceptanceScope = () => ({
    tenantDomain: null,
    layers: [{ layerId: POSTE, style: { markerShape: 'triangle', color: '#f00', offsetX: 2, offsetY: -3, rotationAngle: 45 } }],
    rules: [{ assetTypeId: POSTE, ruleId: 'r1', conditions: [overCapacity], style: { markerShape: 'star', color: '#0f0' } }],
    classifications: [],
    markers: []
});

test('compileTileSetScope: a triangle type and a star rule — a marker layer drawing them, the circle layer the rest', () => {
    const plan = compileTileSetScope(acceptanceScope(), tileLayers(), '');
    const circleId = `${posteId}-point`;
    assert.equal(plan.markers.length, 1);
    const layer = plan.markers[0];
    assert.equal(layer.id, `${circleId}-marker`);
    assert.equal(layer.type, 'symbol');
    assert.equal(layer['source-layer'], posteId);

    const shape = ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'triangle'];
    const image = layer.layout['icon-image'];
    assert.equal(image[0], 'let');
    assert.deepEqual(image.slice(1, 5), ['shape', shape, 'icon', '']);
    assert.deepEqual(layer.filter, ['!=', image, ''], 'the marker layer draws every image');
    assert.deepEqual(plan.layers.get(circleId).filter, ['==', image, ''], 'the circle layer exactly the complement');

    const circlePaint = plan.layers.get(circleId).paint;
    assert.deepEqual(circlePaint['circle-color'], ['case', ruleExpression({ conditions: [overCapacity] }), '#0f0', '#f00']);
    assert.deepEqual(layer.paint['icon-color'], circlePaint['circle-color'], 'each rule\'s color, as the circle\'s');
    assert.deepEqual(layer.paint['icon-halo-color'], circlePaint['circle-stroke-color']);
    assert.deepEqual(layer.paint['icon-translate'], [2, -3], 'the offset, as the circle\'s translate');
    assert.deepEqual(circlePaint['circle-translate'], [2, -3]);
    assert.equal(layer.layout['icon-rotate'], 45);
    assert.equal(layer.layout['icon-size'], 0.5, 'the circle\'s radius 6 over 12');
    assert.equal(layer.paint['icon-halo-width'], 1);

    const point = plan.order.indexOf(circleId), markerAt = plan.order.indexOf(layer.id);
    assert.ok(point >= 0 && markerAt > point, 'the marker layer above its circle layer');
    assert.ok(markerAt < plan.order.indexOf(`${posteId}-aggregate`), 'and below the aggregates');
    assert.ok(!plan.layers.has('other-point') || plan.layers.get('other-point').filter === null, 'another type is untouched');
    assert.equal(plan.markers.some(m => m.id.startsWith('other')), false);
});

test('compileTileSetScope: the catalog\'s triangle type and star rule draw the same without any Project override', () => {
    const scope = {
        tenantDomain: null, layers: [], rules: [],
        markers: [{ assetTypeId: POSTE, type: marker('triangle'), layers: [], rules: [{ ruleId: 'r1', conditions: [overCapacity], marker: marker('star') }] }]
    };
    const plan = compileTileSetScope(scope, tileLayers(), '');
    assert.equal(plan.markers.length, 1);
    assert.deepEqual(plan.markers[0].layout['icon-image'].slice(1, 5),
        ['shape', ['case', ruleExpression({ conditions: [overCapacity] }), 'star', 'triangle'], 'icon', '']);
    assert.equal(plan.markers[0].paint['icon-color'], '#111', 'the tile style\'s own color');
    assert.equal('icon-rotate' in plan.markers[0].layout, false);
});

test('compileTileSetScope: a rule hidden by the scope is out of the marker layer too; a rule\'s rotation is per rule', () => {
    const scope = acceptanceScope();
    scope.rules.push({ assetTypeId: POSTE, conditions: [eq('state', 'retired')], visible: false, style: { rotationAngle: 90 } });
    const plan = compileTileSetScope(scope, tileLayers(), '');
    const visibility = scopeVisibilityFilter(typeScopeOf(scope, POSTE));
    const layer = plan.markers[0];
    assert.deepEqual(layer.filter, ['all', visibility, ['!=', layer.layout['icon-image'], '']]);
    assert.deepEqual(plan.layers.get(`${posteId}-point`).filter, ['all', visibility, ['==', layer.layout['icon-image'], '']]);
    assert.deepEqual(layer.layout['icon-rotate'],
        ['case', ruleExpression(scope.rules[0]), 45, ruleExpression(scope.rules[1]), 90, 45]);
});

test('compileTileSetScope: classification colors and graduated sizes reach the marker layer', () => {
    const scheme = { assetTypeId: POSTE, fieldName: 'load', method: 'uniqueValues', minSize: 4, maxSize: 12,
        classes: [{ value: 'low', color: '#0a0' }, { value: 'high', color: '#a00' }] };
    const scope = { tenantDomain: null, layers: [{ layerId: POSTE, style: { markerShape: 'square' } }], rules: [], classifications: [scheme] };
    const plan = compileTileSetScope(scope, tileLayers(), '');
    const layer = plan.markers[0];
    const c = i => classExpression(scheme, i);
    assert.deepEqual(layer.paint['icon-color'], ['case', c(0), '#0a0', c(1), '#a00', '#111']);
    assert.deepEqual(layer.layout['icon-size'], ['/', ['case', c(0), 4, c(1), 12, 6], 12], 'the graduated radius over 12');
    assert.equal(layer.layout['icon-image'], 'geoassets-marker-square');
    assert.deepEqual(plan.layers.get(`${posteId}-point`).filter, ['!', true], 'a constant shape: no circle left');
});

test('compileTileSetScope: icons draw only once ready (iconIdOf), each URL by its image id', () => {
    const scope = { tenantDomain: null, layers: [{ layerId: POSTE, style: { markerShape: 'icon', iconUrl: '/icons/pole.svg' } }], rules: [] };
    assert.deepEqual(compileTileSetScope(scope, tileLayers(), '').markers, [], 'no icon lookup: circles');
    assert.deepEqual(compileTileSetScope(scope, tileLayers(), '', () => null).markers, [], 'loading: circles');
    const plan = compileTileSetScope(scope, tileLayers(), '', url => iconImageId('https://app.example.com' + url));
    assert.equal(plan.markers[0].layout['icon-image'], iconImageId('https://app.example.com/icons/pole.svg'));
});

test('compileTileSetScope: a silo\'s markers stay on its tile set, the kernel\'s scope never touches it', () => {
    const silo = compileTileSetScope({ ...acceptanceScope(), tenantDomain: siloKey }, siloLayers(), siloKey);
    assert.deepEqual(silo.markers.map(m => m.id), [`geoassets-silo:${siloKey}/${posteId}-point-marker`]);
    assert.equal(silo.markers[0].source, siloSource);
    assert.ok(silo.order.indexOf(silo.markers[0].id) > silo.order.indexOf(`geoassets-silo:${siloKey}/${posteId}-point`));
    assert.deepEqual(compileTileSetScope(acceptanceScope(), siloLayers(), '').markers, [], 'the kernel\'s key over a silo\'s layers');
});

// ─── The overlay (GeoJSON features) ─────────────────────────────────────────────────────────────────────────────────

const resolved = extra => ({ color: '#f00', weight: 2, radius: 6, fillColor: '#0f0', fillOpacity: 0.5, dashArray: null, iconUrl: null, ...extra });

test('effectiveStyle: a resolved style\'s markerShape (lower case, else null), offset and rotation (finite, else null)', () => {
    const f = { properties: { assetTypeId: 't' } };
    const s = effectiveStyle(f, null, resolved({ markerShape: 'Triangle', offsetX: 3, offsetY: Number.NaN, rotation: 30 }));
    assert.equal(s.markerShape, 'triangle');
    assert.equal(s.offsetX, 3);
    assert.equal(s.offsetY, null);
    assert.equal(s.rotation, 30);
    const none = effectiveStyle(f, null, resolved({ markerShape: 'bogus', offsetX: '3' }));
    assert.equal(none.markerShape, null);
    assert.equal(none.offsetX, null, 'a string is no offset');
    assert.equal(none.rotation, null);
    assert.equal(effectiveStyle(f, null, resolved({})).markerShape, null);
    const fallback = effectiveStyle(f, { t: '#123456' }, null);
    assert.equal(effectiveMarkerShape(fallback.markerShape, fallback.iconUrl), 'circle', 'no resolved style: a circle');
});

const point = { id: 7, geometry: { type: 'Point', coordinates: [-38.5, -12.9] }, properties: { assetTypeId: 'poste' } };

test('toSourceFeature: a circle point carries no marker properties — the overlay exactly as before', () => {
    const before = toSourceFeature(point, effectiveStyle(point, null, resolved({})));
    ['__marker', '__rotate', '__iconOffset'].forEach(p => assert.equal(p in before.properties, false, p));
    const circle = toSourceFeature(point, effectiveStyle(point, null, resolved({ markerShape: 'circle', rotation: 30, offsetX: 4 })));
    ['__marker', '__rotate', '__iconOffset'].forEach(p => assert.equal(p in circle.properties, false, `explicit circle: ${p}`));
    const iconNoUrl = toSourceFeature(point, effectiveStyle(point, null, resolved({ markerShape: 'icon' })));
    assert.equal('__marker' in iconNoUrl.properties, false, 'icon without a URL is a circle');
});

test('toSourceFeature: a shaped point carries its image, rotation and offset in icon-size units', () => {
    const style = effectiveStyle(point, null, resolved({ markerShape: 'triangle', rotation: 30, offsetX: 3, offsetY: -6 }));
    const props = toSourceFeature(point, style).properties;
    assert.equal(props.__marker, 'geoassets-marker-triangle');
    assert.equal(props.__rotate, 30);
    assert.deepEqual(props.__iconOffset, [6, -12], 'offset px ÷ (radius 6 ÷ 12)');
    assert.equal(props.__radius, 6);
    assert.equal(props.__color, '#f00');
    assert.equal(props.__fillColor, '#0f0');

    const plain = toSourceFeature(point, effectiveStyle(point, null, resolved({ markerShape: 'star' }))).properties;
    assert.equal(plain.__marker, 'geoassets-marker-star');
    assert.equal('__rotate' in plain, false);
    assert.equal('__iconOffset' in plain, false);
    const zero = toSourceFeature(point, effectiveStyle(point, null, resolved({ markerShape: 'star', offsetX: 0, offsetY: 0, rotation: 0 }))).properties;
    assert.equal('__iconOffset' in zero, false, 'a zero offset is none');
    assert.equal('__rotate' in zero, false, 'a zero rotation is none (the layer\'s default 0)');
    const noRadius = toSourceFeature(point, { color: '#f00', markerShape: 'square', offsetX: 4 }).properties;
    close(noRadius.__iconOffset[0], 4 / (8 / 12), 'the overlay\'s default radius 8');
});

test('toSourceFeature: an icon needs the map — by default a circle; markerImageFor answers its image', () => {
    const style = effectiveStyle(point, null, resolved({ iconUrl: '/icons/pole.png' }));
    assert.equal('__marker' in toSourceFeature(point, style).properties, false);
    const seen = [];
    const props = toSourceFeature(point, style, s => { seen.push(s); return 'icon-id'; }).properties;
    assert.equal(props.__marker, 'icon-id');
    assert.equal(seen[0], style);
    assert.equal('__marker' in toSourceFeature(point, style, null).properties, false, 'no lookup: no marker');
    assert.equal('__marker' in toSourceFeature(point, style, () => '').properties, false);
});

// ─── Leaflet (geoassets.js): the point marker of a style, through its public API in a sandbox ───────────────────────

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
            const point = opts.pointToLayer(feature, { lat, lng: lon });
            created.push(point);
            opts.onEachFeature?.(feature, point);
            return { addTo() { return this; }, eachLayer(fn) { fn(point); }, getLayers: () => [point] };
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

test('Leaflet: a built-in shape is an inline SVG polygon divIcon in the circle\'s colors; a circle stays a circleMarker', () => {
    const { draw } = leafletSandbox(undefined);
    const circle = draw('c', {});
    assert.equal(circle.kind, 'circleMarker');
    assert.equal(circle.circle.radius, 6);
    const triangle = draw('t', { markerShape: 'triangle', rotation: 30, offsetX: 2, offsetY: 1 });
    assert.equal(triangle.kind, 'marker');
    assert.equal(triangle.icon.type, 'divIcon');
    const svg = triangle.icon.html;
    assert.equal(svg.tag, 'svg');
    const polygon = svg.children[0];
    assert.equal(polygon.tag, 'polygon');
    assert.equal(polygon.attrs.fill, '#0f0');
    assert.equal(polygon.attrs.stroke, '#f00');
    assert.match(polygon.attrs.transform, /^rotate\(30 /);
    assert.equal(polygon.attrs.points.split(' ').length, 3);
    const c = triangle.icon.iconSize[0] / 2;
    assert.deepEqual([...triangle.icon.iconAnchor], [c - 2, c - 1], 'shifted by the offset');
    assert.equal(draw('s', { markerShape: 'STAR' }).icon.html.children[0].attrs.points.split(' ').length, 10, 'any case');
});

test('Leaflet: an icon from the page, the gateway or a listed origin is an L.icon; any other is never requested — a circle and one warning', () => {
    const { draw, warnings } = leafletSandbox({ gatewayBaseUrl: 'https://gw.example.com:8090/', iconOrigins: ['https://icons.example.net'] });
    assert.equal(draw('p', { iconUrl: '/icons/pole.png' }).icon.type, 'icon', 'the page\'s');
    assert.equal(draw('g', { markerShape: 'icon', iconUrl: 'https://gw.example.com:8090/i/pole.svg' }).icon.iconUrl, 'https://gw.example.com:8090/i/pole.svg');
    assert.equal(draw('l', { iconUrl: 'https://icons.example.net/a.png' }).icon.type, 'icon', 'listed');
    assert.equal(warnings.length, 0);

    const refused = draw('u', { iconUrl: 'https://evil.example.org/a.png' });
    assert.equal(refused.kind, 'circleMarker');
    draw('u2', { iconUrl: 'https://evil.example.org/b.png' });
    assert.equal(warnings.filter(w => w.includes('https://evil.example.org')).length, 1, 'warned once per origin');
    assert.equal(draw('d', { iconUrl: 'data:image/svg+xml,<svg/>' }).kind, 'circleMarker', 'not http(s)');
    assert.equal(draw('t', { markerShape: 'triangle', iconUrl: 'https://evil.example.org/a.png' }).icon.type, 'divIcon',
        'a set shape never asks for the icon');
});

test('Leaflet: past 64 distinct icons on one map, the others are circles (warned once)', () => {
    const { draw, warnings } = leafletSandbox(undefined);
    for (let i = 0; i < ICON_LIMITS.maxIcons; i++) assert.equal(draw('i' + i, { iconUrl: `/icons/${i}.png` }).icon.type, 'icon');
    assert.equal(draw('again', { iconUrl: '/icons/0.png' }).icon.type, 'icon', 'a known icon is not a new one');
    assert.equal(draw('over', { iconUrl: '/icons/64.png' }).kind, 'circleMarker');
    draw('over2', { iconUrl: '/icons/65.png' });
    assert.equal(warnings.filter(w => w.includes('64')).length, 1);
});
