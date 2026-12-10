// Pure helpers of geoassets.maplibre.js (XD01-435). Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.maplibre.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import {
    planStyleUpdate, tileVersionOf, tokenScopeOf, isUnder, stateGroups, stateExpression, overZoomStops, dashArrayOf, effectiveStyle,
    toSourceFeature, wmsTileUrl, expandSubdomains, boundsOf, nearestVertex, featureIdOf, roundGeometry, toMapLibreZoom,
    fromMapLibreZoom, LIBRARIES, rasterTierOf, tileStyleInfo, withoutHiddenIds, tileBoundsOf, tileVertices, isTileSource, tileSetKeyOfHit,
    LOCAL_LIBRARIES, librariesFor, PACK_PROTOCOL, packTileTemplate, parsePackTileUrl, mvtLayerNames, packVectorLayers,
    toArrayBuffer, isRepeatedContextMenu, SILO_ID_PREFIX, isTenantDomain, tileSetKeyOf, scopedTileId, unscopeTileId,
    scopeTileStyle, siloTilesScope, siloStyleUrl, tokenSetFor, createTileSet, isTileLayerOff, wmsTokenScope,
    tileSetReadOnly, numericValue, styleOffset, styleRotation, tileSetScopeOf, typeScopeOf, ruleConditionExpression,
    ruleExpression, ruleMatchExpression, classExpression, ruleConditionHolds, matchedRuleIndex, classIndexOf, graduatedSize,
    combineFilters, scopeVisibilityFilter, scopedPropertyValue, tileLayerOrder, isTileFeatureUnselectable,
    compileTileSetScope, LABEL_FONT_STACK, GLYPHS_PATH, LABEL_DEFAULTS, glyphsUrlFor, labelFontSize, labelTextOffset,
    labelZoomRange, labelLayerOf, labelLayersOf
} from '../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js';
import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';

const style = (v, layers = [{ id: 't-point', type: 'circle', source: 'geoassets', 'source-layer': 't' }], raster = false) => ({
    version: 8,
    metadata: { 'geoassets:version': v },
    sources: Object.assign(
        { geoassets: { type: 'vector', tiles: [`https://gw/tiles/assets/${v}/{z}/{x}/{y}.mvt`], maxzoom: 18, promoteId: 'id' } },
        raster ? { 'geoassets-raster': { type: 'raster', tiles: [`https://gw/tiles/assets/${v}/{z}/{x}/{y}.png`], tileSize: 256 } } : {}),
    layers
});

test('the first style rebuilds', () => {
    assert.deepEqual(planStyleUpdate(null, style('a-1-0.1')), { kind: 'rebuild', tiles: [] });
});

test('the same style changes nothing', () => {
    assert.deepEqual(planStyleUpdate(style('a-1-0.1'), style('a-1-0.1')), { kind: 'none', tiles: [] });
});

test('a new {v} with the same layers only re-points the tile URLs of every source', () => {
    const plan = planStyleUpdate(style('a-1-0.1', undefined, true), style('a-1-0.2', undefined, true));
    assert.equal(plan.kind, 'tiles');
    assert.deepEqual(plan.tiles, [
        { sourceId: 'geoassets', tiles: ['https://gw/tiles/assets/a-1-0.2/{z}/{x}/{y}.mvt'] },
        { sourceId: 'geoassets-raster', tiles: ['https://gw/tiles/assets/a-1-0.2/{z}/{x}/{y}.png'] }
    ]);
});

test('changed layers, a source added or a source property changed rebuild', () => {
    assert.equal(planStyleUpdate(style('a-1-0.1'), style('b-1-0.1', [{ id: 'other', type: 'fill', source: 'geoassets' }])).kind, 'rebuild');
    assert.equal(planStyleUpdate(style('a-1-0.1'), style('a-1-0.2', undefined, true)).kind, 'rebuild');
    const next = style('a-1-0.2');
    next.sources.geoassets.maxzoom = 20;
    assert.equal(planStyleUpdate(style('a-1-0.1'), next).kind, 'rebuild');
});

test('no next style changes nothing', () => {
    assert.deepEqual(planStyleUpdate(style('a'), null), { kind: 'none', tiles: [] });
});

test('the version is the metadata entry, else null', () => {
    assert.equal(tileVersionOf(style('a-1-0.7')), 'a-1-0.7');
    assert.equal(tileVersionOf({}), null);
    assert.equal(tileVersionOf({ metadata: { 'geoassets:version': '' } }), null);
    assert.equal(tileVersionOf(null), null);
});

test('the token goes under the style directory of the same origin only', () => {
    const scope = tokenScopeOf('https://gw.example/prefix/tiles/style.json');
    assert.equal(scope, 'https://gw.example/prefix/tiles/');
    assert.ok(isUnder('https://gw.example/prefix/tiles/assets/v/1/2/3.mvt', scope));
    assert.ok(!isUnder('https://gw.example/prefix/api/features', scope));
    assert.ok(!isUnder('https://evil.example/prefix/tiles/assets/v/1/2/3.mvt', scope));
    assert.ok(!isUnder('http://gw.example/prefix/tiles/x.mvt', scope));
    assert.ok(!isUnder('not a url', scope));
    assert.ok(!isUnder('https://gw.example/prefix/tiles/x', null));
    assert.equal(tokenScopeOf('not a url'), null);
});

test('state groups: the highlight wins and an id is in one group only', () => {
    const groups = stateGroups(new Map([['a', 'selected'], ['b', 'selected'], ['c', 'disabled']]), new Set(['b']));
    assert.deepEqual(groups, [{ name: 'selected', ids: ['a'] }, { name: 'highlighted', ids: ['b'] }, { name: 'disabled', ids: ['c'] }]);
    assert.deepEqual(stateGroups(new Map(), new Set()), []);
});

test('the state expression matches the ids and keeps the base elsewhere', () => {
    const groups = [{ name: 'selected', ids: ['a'] }, { name: 'disabled', ids: ['c'] }];
    const value = name => (name === 'selected' ? '#89b4fa' : null);
    assert.deepEqual(stateExpression('#ff0000', groups, value),
        ['match', ['to-string', ['id']], ['a'], '#89b4fa', ['c'], '#ff0000', '#ff0000']);
    assert.equal(stateExpression('#ff0000', [], value), '#ff0000');
    const zoomed = ['interpolate', ['linear'], ['zoom'], 5, 1, 10, 3];
    assert.deepEqual(stateExpression(zoomed, groups, value), ['interpolate', ['linear'], ['zoom'], 5,
        ['match', ['to-string', ['id']], ['a'], '#89b4fa', ['c'], 1, 1], 10,
        ['match', ['to-string', ['id']], ['a'], '#89b4fa', ['c'], 3, 3]]);
    const stepped = ['step', ['zoom'], 1, 10, 3];
    assert.equal(stateExpression(stepped, groups, value), stepped, 'a non-curve zoom expression is returned as is');
});

test('dash arrays are converted to line widths', () => {
    assert.deepEqual(dashArrayOf('8 6', 2), [4, 3]);
    assert.deepEqual(dashArrayOf('4,3', 0), [4, 3]);
    assert.equal(dashArrayOf(null, 2), null);
    assert.equal(dashArrayOf('5', 2), null);
});

test('the effective style is the resolved one, else the type colour', () => {
    const f = { properties: { assetTypeId: 't' } };
    assert.equal(effectiveStyle(f, { t: '#123456' }, null).color, '#123456');
    assert.equal(effectiveStyle(f, null, null).color, '#3388ff');
    assert.equal(effectiveStyle(f, null, { color: '#abcdef', weight: 2, dashArray: '' }).dashArray, null);
});

test('a source feature carries its promoted id, type, name and style', () => {
    const f = toSourceFeature(
        { type: 'Feature', id: 42, geometry: { type: 'Point', coordinates: [1, 2] }, properties: { assetTypeId: 't', name: 'Pole', customAttributes: { a: 1 } } },
        { color: '#111111', weight: 2, radius: 6, fillColor: '#222222', fillOpacity: 0.5, dashArray: '4 2' });
    assert.deepEqual(f, {
        type: 'Feature', id: '42', geometry: { type: 'Point', coordinates: [1, 2] },
        properties: { id: '42', assetTypeId: 't', name: 'Pole', __color: '#111111', __weight: 2, __radius: 6, __fillColor: '#222222', __fillOpacity: 0.5, __dash: [2, 1] }
    });
    assert.equal(toSourceFeature({ id: 'x', geometry: null }, {}).properties.assetTypeId, 'default');
});

test('WMS tiles are asked on the EPSG:3857 grid', () => {
    const url = wmsTileUrl('https://ows.example/wms', { layers: 'roads', version: '1.1.1' });
    assert.ok(url.startsWith('https://ows.example/wms?SERVICE=WMS&REQUEST=GetMap&VERSION=1.1.1&LAYERS=roads'));
    assert.ok(url.includes('SRS=EPSG%3A3857'));
    assert.ok(url.endsWith('&BBOX={bbox-epsg-3857}'));
    assert.ok(wmsTileUrl('https://ows.example/wms?map=x', { version: '1.3.0' }).includes('?map=x&SERVICE=WMS') );
    assert.ok(wmsTileUrl('https://ows.example/wms', { version: '1.3.0' }).includes('CRS=EPSG%3A3857'));
});

test('subdomains are expanded', () => {
    assert.deepEqual(expandSubdomains('https://{s}.t/{z}/{x}/{y}.png'), ['https://a.t/{z}/{x}/{y}.png', 'https://b.t/{z}/{x}/{y}.png', 'https://c.t/{z}/{x}/{y}.png']);
    assert.deepEqual(expandSubdomains('https://t/{z}/{x}/{y}.png'), ['https://t/{z}/{x}/{y}.png']);
});

test('bounds of every geometry kind', () => {
    assert.deepEqual(boundsOf({ type: 'Point', coordinates: [1, 2] }), [1, 2, 1, 2]);
    assert.deepEqual(boundsOf({ type: 'Polygon', coordinates: [[[0, 0], [2, 0], [2, 3], [0, 0]]] }), [0, 0, 2, 3]);
    assert.deepEqual(boundsOf({ type: 'GeometryCollection', geometries: [{ type: 'Point', coordinates: [5, 5] }, { type: 'LineString', coordinates: [[-1, 0], [1, 1]] }] }), [-1, 0, 5, 5]);
    assert.equal(boundsOf(null), null);
});

test('the nearest vertex within the distance, in the snap scope', () => {
    const project = ([x, y]) => ({ x: x * 10, y: y * 10 });
    const features = [
        { properties: { assetTypeId: 'a' }, geometry: { type: 'LineString', coordinates: [[1, 1], [3, 3]] } },
        { properties: { assetTypeId: 'b' }, geometry: { type: 'Point', coordinates: [1.2, 1] } }
    ];
    assert.deepEqual(nearestVertex({ x: 11, y: 10 }, features, project, 15), [1.2, 1]);
    assert.deepEqual(nearestVertex({ x: 11, y: 10 }, features, project, 15, f => f.properties.assetTypeId === 'a'), [1, 1]);
    assert.equal(nearestVertex({ x: 100, y: 100 }, features, project, 15), undefined);
});

test('the feature id is the promoted property, else the feature id', () => {
    assert.equal(featureIdOf({ id: 7, properties: { id: 'pole-1' } }), 'pole-1');
    assert.equal(featureIdOf({ id: 7, properties: {} }), '7');
    assert.equal(featureIdOf({ properties: { id: '' } }), null);
    assert.equal(featureIdOf(null), null);
});

test('geometries are rounded to terra-draw\'s precision', () => {
    assert.deepEqual(roundGeometry({ type: 'Point', coordinates: [1.1234567891234, 2] }), { type: 'Point', coordinates: [1.123456789, 2] });
    assert.deepEqual(roundGeometry({ type: 'Polygon', coordinates: [[[0.0000000001, 1]]] }), { type: 'Polygon', coordinates: [[[0, 1]]] });
});

test('zooms cross the contract in the 256 px scale', () => {
    assert.equal(toMapLibreZoom(15), 14);
    assert.equal(fromMapLibreZoom(14), 15);
});

test('every CDN library is an exact version with SRI', () => {
    for (const lib of Object.values(LIBRARIES)) {
        const url = lib.src || lib.href;
        assert.match(url, /^https:\/\/unpkg\.com\/[a-z-]+@\d+\.\d+\.\d+\//);
        assert.match(lib.integrity, /^sha384-[A-Za-z0-9+/=]{64}$/);
    }
});

// ─── XD01-436: the hybrid LOD renderer's helpers ─────────────────────────────────────────────────────────────────────

const rasterLayer = (minzoom, maxzoom) => Object.assign({ id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' },
    minzoom === undefined ? {} : { minzoom }, maxzoom === undefined ? {} : { maxzoom });

test('the raster tier is the raster layer\'s zooms, maxzoom exclusive', () => {
    assert.deepEqual(rasterTierOf(style('v', [rasterLayer(0, 14)], true)), { minZoom: 0, maxZoom: 13 });
    assert.deepEqual(rasterTierOf(style('v', [rasterLayer(4, 12)], true)), { minZoom: 4, maxZoom: 11 });
    assert.deepEqual(rasterTierOf(style('v', [rasterLayer(10)], true)), { minZoom: 10, maxZoom: 24 }, 'no maxzoom = up to the top');
});

test('no raster layer, or no raster source, is no raster tier (the default LOD policy)', () => {
    assert.equal(rasterTierOf(style('v')), null);
    assert.equal(rasterTierOf(style('v', [rasterLayer(0, 14)], false)), null);
    assert.equal(rasterTierOf(style('v', [rasterLayer(5, 5)], true)), null, 'an empty run');
    assert.equal(rasterTierOf(null), null);
});

test('the style info carries {v}, the raster tier and the rounded zoom', () => {
    assert.deepEqual(tileStyleInfo(style('a-1-0.2', [rasterLayer(0, 14)], true), 12.6),
        { version: 'a-1-0.2', rasterMinZoom: 0, rasterMaxZoom: 13, zoom: 13 });
    assert.deepEqual(tileStyleInfo(style('a-1-0.2'), 15),
        { version: 'a-1-0.2', rasterMinZoom: null, rasterMaxZoom: null, zoom: 15 });
});

test('hidden ids are filtered out of a vector tile layer, keeping its own filter', () => {
    const own = ['match', ['geometry-type'], ['Point', 'MultiPoint'], true, false];
    assert.equal(withoutHiddenIds(own, []), own);
    assert.equal(withoutHiddenIds(undefined, []), null);
    assert.deepEqual(withoutHiddenIds(own, ['a', 7]),
        ['all', own, ['!', ['in', ['to-string', ['get', 'id']], ['literal', ['a', '7']]]]]);
    assert.deepEqual(withoutHiddenIds(null, ['a']), ['!', ['in', ['to-string', ['get', 'id']], ['literal', ['a']]]]);
});

test('tile bounds in degrees', () => {
    assert.deepEqual(tileBoundsOf(0, 0, 0).map(n => +n.toFixed(6)), [-180, -85.051129, 180, 85.051129]);
    const [w, s, e, n] = tileBoundsOf(1, 1, 0);
    assert.deepEqual([w, e], [0, 180]);
    assert.ok(s === 0 && n > 85);
});

test('a tile feature\'s snap vertices are the ones inside its own tile (not its clipped ends)', () => {
    // Tile 1/1/0 is the north-east quarter: [0, 0] … [180, 85]. A line clipped at the buffer: its west end is past x = 0.
    const clipped = { _z: 1, _x: 1, _y: 0, geometry: { type: 'LineString', coordinates: [[-0.5, 10], [10, 10], [20, 20]] } };
    assert.deepEqual(tileVertices(clipped), [[10, 10], [20, 20]]);
    const onTheEdge = { _z: 1, _x: 1, _y: 0, geometry: { type: 'Point', coordinates: [0, 10] } };
    assert.deepEqual(tileVertices(onTheEdge), [[0, 10]]);
    const noTile = { geometry: { type: 'LineString', coordinates: [[-0.5, 10], [10, 10]] } };
    assert.deepEqual(tileVertices(noTile), [[-0.5, 10], [10, 10]], 'a feature without its tile keeps every position');
});

test('the tile style\'s sources are the kernel\'s own and its keyed ones (XD01-459), never the features\' overlay', () => {
    assert.equal(isTileSource('geoassets'), true);
    assert.equal(isTileSource('geoassets-raster'), true);
    assert.equal(isTileSource('geoassets-source-mvt-basemap'), true);
    assert.equal(isTileSource('geoassets-source-png-ortho'), true);
    assert.equal(isTileSource('geoassets-features'), false);
    assert.equal(isTileSource('osm'), false);
    assert.equal(isTileSource(undefined), false);
});

// ─── XD01-460: MAUI's bundled libraries and offline map packs ────────────────────────────────────────────────────────

const MAUI_LIBRARIES = new URL('../../apps/GeoAssets.MAUI/wwwroot/lib/maplibre/', import.meta.url);

test('the libraries MAUI bundles are the pinned files, byte for byte (their SRI)', () => {
    for (const lib of Object.values(LOCAL_LIBRARIES)) {
        const bytes = readFileSync(new URL(lib.path, MAUI_LIBRARIES));
        assert.equal('sha384-' + createHash('sha384').update(bytes).digest('base64'), lib.integrity, lib.path);
        assert.match(lib.path, /^[a-z-]+@\d+\.\d+\.\d+\/dist\//);
    }
    assert.equal(LOCAL_LIBRARIES.maplibreCss.integrity, LIBRARIES.maplibreCss.integrity);
    assert.equal(LOCAL_LIBRARIES.terraDraw.integrity, LIBRARIES.terraDraw.integrity);
    assert.equal(LOCAL_LIBRARIES.terraDrawAdapter.integrity, LIBRARIES.terraDrawAdapter.integrity);
    assert.ok(LIBRARIES.maplibre.src.includes('maplibre-gl@5.24.0/') && LOCAL_LIBRARIES.maplibre.path.startsWith('maplibre-gl@5.24.0/'),
        'the same MapLibre version as the CDN\'s');
});

test('without a library base the CDN is used, as on the Web', () => {
    assert.equal(librariesFor(null, 'https://0.0.0.1/'), LIBRARIES);
    assert.equal(librariesFor('  ', 'https://0.0.0.1/'), LIBRARIES);
    assert.equal(librariesFor(undefined, 'https://0.0.0.1/'), LIBRARIES);
});

test('a relative library base is the page\'s own origin — no script origin in the CSP', () => {
    for (const origin of ['https://0.0.0.1/', 'app://0.0.0.1/']) {
        const libs = librariesFor('lib/maplibre', origin);
        assert.equal(libs.maplibre.src, new URL('lib/maplibre/maplibre-gl@5.24.0/dist/maplibre-gl-csp.js', origin).href);
        assert.equal(libs.maplibreWorker.src, new URL('lib/maplibre/maplibre-gl@5.24.0/dist/maplibre-gl-csp-worker.js', origin).href);
        assert.equal(libs.maplibreCss.href, new URL('lib/maplibre/maplibre-gl@5.24.0/dist/maplibre-gl.css', origin).href);
        assert.equal(libs.terraDraw.src, new URL('lib/maplibre/terra-draw@1.37.0/dist/terra-draw.umd.js', origin).href);
        for (const lib of Object.values(libs)) assert.equal(new URL(lib.src || lib.href).origin, new URL(origin).origin);
        assert.equal(libs.maplibre.global, 'maplibregl');
        assert.equal(libs.terraDrawAdapter.global, 'terraDrawMaplibreGlAdapter');
        assert.equal(libs.maplibre.integrity, LOCAL_LIBRARIES.maplibre.integrity);
    }
    assert.equal(librariesFor('lib/maplibre/', 'https://0.0.0.1/').maplibre.src, librariesFor('lib/maplibre', 'https://0.0.0.1/').maplibre.src);
});

test('a pack tile URL round-trips its key and tile, and nothing else parses', () => {
    const template = packTileTemplate('p 7/ä');
    assert.ok(template.startsWith(PACK_PROTOCOL + '://'));
    const url = template.replace('{z}', '12').replace('{x}', '2045').replace('{y}', '1500');
    assert.deepEqual(parsePackTileUrl(url), { key: 'p 7/ä', z: 12, x: 2045, y: 1500 });
    assert.deepEqual(parsePackTileUrl('geoassets-pack://p1/0/0/0'), { key: 'p1', z: 0, x: 0, y: 0 });
    for (const bad of [
        'geoassets-pack://p1/1/2/0', 'geoassets-pack://p1/1/0/2', 'geoassets-pack://p1/25/0/0', 'geoassets-pack://p1/a/0/0',
        'geoassets-pack://p1/1/0', 'geoassets-pack://p1/1/0/0?x', 'https://gw/tiles/1/0/0', 'geoassets-pack://%E0%A4%A/1/0/0',
        'geoassets-pack:///1/0/0', null, undefined
    ]) assert.equal(parsePackTileUrl(bad), null, String(bad));
});

// A hand-encoded MVT: layers "poles" (one feature, extent), "lines", "poles" again.
const varint = n => { const out = []; do { let b = n & 0x7f; n >>>= 7; if (n) b |= 0x80; out.push(b); } while (n); return out; };
const field = (number, bytes) => [...varint((number << 3) | 2), ...varint(bytes.length), ...bytes];
const text = s => [...new TextEncoder().encode(s)];
const mvtLayer = (name, extra = []) => field(3, [...varint((15 << 3) | 0), 2, ...field(1, text(name)), ...extra]);

test('the layer names of a vector tile are read from its protobuf, each once', () => {
    const feature = field(2, [...varint((1 << 3) | 0), 7, ...varint((3 << 3) | 0), 1]);
    const tile = new Uint8Array([...mvtLayer('poles', [...feature, ...varint((5 << 3) | 0), ...varint(4096)]), ...mvtLayer('Áreas'), ...mvtLayer('poles')]);
    assert.deepEqual(mvtLayerNames(tile), ['poles', 'Áreas']);
    assert.deepEqual(mvtLayerNames(tile.buffer), ['poles', 'Áreas']);
    assert.deepEqual(mvtLayerNames(new Uint8Array(0)), []);
    assert.deepEqual(mvtLayerNames(null), []);
    assert.deepEqual(mvtLayerNames(tile.subarray(0, tile.length - 3)), ['poles', 'Áreas'], 'a truncated tile answers what was read');
    assert.deepEqual(mvtLayerNames(new Uint8Array([0xff, 0xff])), []);
});

test('a pack\'s vector layers draw each geometry of one MVT layer in the pack colours', () => {
    const layers = packVectorLayers('geoassets-pack-p1-', 'geoassets-pack-p1', 'poles', 0, { point: '#ff0000' });
    assert.deepEqual(layers.map(l => [l.id, l.type]), [
        ['geoassets-pack-p1-0-fill', 'fill'], ['geoassets-pack-p1-0-outline', 'line'],
        ['geoassets-pack-p1-0-line', 'line'], ['geoassets-pack-p1-0-point', 'circle']]);
    for (const l of layers) {
        assert.equal(l.source, 'geoassets-pack-p1');
        assert.equal(l['source-layer'], 'poles');
    }
    assert.equal(layers[3].paint['circle-color'], '#ff0000');
    assert.equal(layers[2].paint['line-color'], '#3498db', 'a colour not given is the default line type\'s');
    assert.equal(layers[0].paint['fill-color'], '#2ecc71');
    assert.deepEqual(layers[3].filter, ['match', ['geometry-type'], ['Point', 'MultiPoint'], true, false]);
});

test('tile bytes from .NET become an ArrayBuffer of their own; none is null', () => {
    const backing = new Uint8Array([9, 1, 2, 3, 9]);
    const view = backing.subarray(1, 4);
    assert.deepEqual([...new Uint8Array(toArrayBuffer(view))], [1, 2, 3]);
    assert.deepEqual([...new Uint8Array(toArrayBuffer([4, 5]))], [4, 5]);
    const own = new Uint8Array([6]).buffer;
    assert.equal(toArrayBuffer(own), own);
    for (const none of [null, undefined, new Uint8Array(0), new ArrayBuffer(0), [], 'AQI=']) assert.equal(toArrayBuffer(none), null);
});

test('a context menu within 800 ms of the last one is the same gesture', () => {
    assert.equal(isRepeatedContextMenu(null, 1000), false);
    assert.equal(isRepeatedContextMenu(1000, 1500), true);
    assert.equal(isRepeatedContextMenu(1000, 1800), false);
    assert.equal(isRepeatedContextMenu(2000, 1000), false);
});

// ─── Silo tile sets (XD01-484) ───────────────────────────────────────────────────────────────────────────────────────

test('a tile set key is the silo domain in lower case, blank for the kernel, null for anything but a host name', () => {
    for (const none of [undefined, null, '']) assert.equal(tileSetKeyOf(none), '');
    assert.equal(tileSetKeyOf('COELBA.local'), 'coelba.local');
    assert.equal(tileSetKeyOf('silo-1.example.com'), 'silo-1.example.com');
    for (const bad of ['coelba local', 'coelba.local/x', '../tiles', '-coelba.local', 'coelba..local', 'a/b', 42])
        assert.equal(tileSetKeyOf(bad), null, String(bad));
    assert.equal(isTenantDomain('localhost'), true);
    assert.equal(isTenantDomain('coelba.local\r\nX: 1'), false);
});

test('entry-scoped ids: the kernel keeps its style ids, a silo prefixes them, and they parse back', () => {
    assert.equal(scopedTileId('', 'geoassets'), 'geoassets');
    assert.equal(scopedTileId('coelba.local', 'geoassets'), SILO_ID_PREFIX + 'coelba.local/geoassets');
    assert.deepEqual(unscopeTileId('geoassets-silo:coelba.local/geoassets-raster'), { key: 'coelba.local', id: 'geoassets-raster' });
    assert.deepEqual(unscopeTileId('geoassets-silo:cemar.local/t-point/x'), { key: 'cemar.local', id: 't-point/x' });
    assert.deepEqual(unscopeTileId('geoassets'), { key: '', id: 'geoassets' });
    assert.deepEqual(unscopeTileId('geoassets-silo:nokey'), { key: '', id: 'geoassets-silo:nokey' });
    assert.equal(isTileSource('geoassets-silo:coelba.local/geoassets'), true);
    assert.equal(isTileSource('geoassets-silo:coelba.local/geoassets-source-mvt-roads'), true);
    assert.equal(isTileSource('geoassets-silo:coelba.local/osm'), false);
});

test('a silo style is scoped whole — sources, layer ids and layer sources — so the kernel and two silos never collide', () => {
    const silo = v => ({
        version: 8, metadata: { 'geoassets:version': v },
        sources: {
            geoassets: { type: 'vector', tiles: ['https://gw/silos/x/tiles/assets/' + v + '/{z}/{x}/{y}.mvt'], promoteId: 'id' },
            'geoassets-raster': { type: 'raster', tiles: ['https://gw/silos/x/tiles/assets/' + v + '/{z}/{x}/{y}.png'] }
        },
        layers: [
            { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster', maxzoom: 12 },
            { id: 't-point', type: 'circle', source: 'geoassets', 'source-layer': 't', minzoom: 12 },
            { id: 'background', type: 'background' }
        ]
    });
    const kernel = silo('k-1');
    assert.equal(scopeTileStyle(kernel, ''), kernel, 'the kernel style is used as it is');
    const coelba = scopeTileStyle(silo('c-1'), 'coelba.local');
    const cemar = scopeTileStyle(silo('m-1'), 'cemar.local');
    assert.deepEqual(Object.keys(coelba.sources), ['geoassets-silo:coelba.local/geoassets', 'geoassets-silo:coelba.local/geoassets-raster']);
    assert.deepEqual(coelba.layers.map(l => [l.id, l.source]), [
        ['geoassets-silo:coelba.local/geoassets-raster', 'geoassets-silo:coelba.local/geoassets-raster'],
        ['geoassets-silo:coelba.local/t-point', 'geoassets-silo:coelba.local/geoassets'],
        ['geoassets-silo:coelba.local/background', undefined]
    ]);
    assert.equal(coelba.layers[1]['source-layer'], 't', 'the MVT layer name is the asset type, unscoped');
    const sourceIds = [kernel, coelba, cemar].flatMap(st => Object.keys(st.sources));
    const layerIds = [kernel, coelba, cemar].flatMap(st => st.layers.map(l => l.id));
    assert.equal(new Set(sourceIds).size, sourceIds.length, 'no source id twice across the kernel and the two silos');
    assert.equal(new Set(layerIds).size, layerIds.length, 'no layer id twice across the kernel and the two silos');
    assert.equal(silo('c-1').sources.geoassets !== undefined, true, 'the style read is not changed');
    assert.deepEqual(rasterTierOf(coelba, 'coelba.local'), { minZoom: 0, maxZoom: 11 });
    assert.equal(rasterTierOf(coelba), null, 'a silo tier is found under its own key only');
    assert.deepEqual(tileStyleInfo(coelba, 9, 'coelba.local'), { version: 'c-1', rasterMinZoom: 0, rasterMaxZoom: 11, zoom: 9 });
    const next = scopeTileStyle(silo('c-2'), 'coelba.local');
    const plan = planStyleUpdate(coelba, next);
    assert.equal(plan.kind, 'tiles', 'a new {v} of the silo only re-points its own sources');
    assert.deepEqual(plan.tiles.map(t => t.sourceId), ['geoassets-silo:coelba.local/geoassets', 'geoassets-silo:coelba.local/geoassets-raster']);
});

test('a silo style and token scope are its /silos/{domain}/tiles/ under the gateway', () => {
    assert.equal(siloTilesScope('https://gw.example/', 'coelba.local'), 'https://gw.example/silos/coelba.local/tiles/');
    assert.equal(siloTilesScope('https://gw.example', 'coelba.local'), 'https://gw.example/silos/coelba.local/tiles/');
    assert.equal(siloTilesScope('https://gw.example/geo?x=1#y', 'cemar.local'), 'https://gw.example/geo/silos/cemar.local/tiles/');
    assert.equal(siloStyleUrl('http://localhost:8090/', 'coelba.local'), 'http://localhost:8090/silos/coelba.local/tiles/style.json');
    for (const [gw, d] of [[null, 'coelba.local'], ['https://gw/', '../x'], ['https://gw/', 'a/b'], ['javascript:alert(1)', 'x'], ['not a url', 'x']])
        assert.equal(siloTilesScope(gw, d), null, gw + ' ' + d);
});

test('the bearer goes to the most specific tile set whose scope holds the URL, and to no other origin or path', () => {
    const kernel = { key: '', tokenScope: tokenScopeOf('https://gw/tiles/style.json') };
    const coelba = { key: 'coelba.local', tokenScope: siloTilesScope('https://gw/', 'coelba.local') };
    const cemar = { key: 'cemar.local', tokenScope: siloTilesScope('https://gw/', 'cemar.local') };
    const sets = [kernel, coelba, cemar];
    assert.equal(tokenSetFor(sets, 'https://gw/tiles/assets/v/1/2/3.mvt'), kernel);
    assert.equal(tokenSetFor(sets, 'https://gw/silos/coelba.local/tiles/assets/v/1/2/3.mvt'), coelba);
    assert.equal(tokenSetFor(sets, 'https://gw/silos/cemar.local/tiles/sources/roads/v/1/2/3.png'), cemar);
    for (const none of [
        'https://gw/silos/other.local/tiles/assets/v/1/2/3.mvt', 'https://gw/silos/coelba.local/api/geoassets/features',
        'https://elsewhere/silos/coelba.local/tiles/assets/v/1/2/3.mvt', 'http://gw/tiles/assets/v/1/2/3.mvt',
        'https://a.tile.openstreetmap.org/1/2/3.png', 'geoassets-pack://p1/1/2/3'])
        assert.equal(tokenSetFor(sets, none), null, none);
    const wide = { key: '', tokenScope: 'https://gw/' };
    assert.equal(tokenSetFor([wide, coelba], 'https://gw/silos/coelba.local/tiles/x.mvt'), coelba, 'the silo wins over a wider kernel scope');
    assert.equal(tokenSetFor([wide, coelba], 'https://gw/tiles/x.mvt'), wide);
    assert.equal(tokenSetFor([], 'https://gw/tiles/x.mvt'), null);
    assert.equal(tokenSetFor([{ key: '', tokenScope: null }], 'https://gw/tiles/x.mvt'), null);
});

// XD01-486: the kernel's tiles are drawn only while a kernel entry is on the map (HybridLodMapLayerRenderer shows them).
test('a tile set starts hidden, the kernel\'s as a silo\'s, until showTileLayers', () => {
    const kernel = createTileSet({}, '', null, null);
    const silo = createTileSet({}, 'coelba.local', null, null);
    assert.equal(kernel.tilesHidden, true);
    assert.equal(silo.tilesHidden, true);
    assert.equal(kernel.readOnly, false);
    assert.equal(silo.readOnly, true);
});

// XD01-495: a silo's tiles are editable only when showTileLayers says its entry may edit (readOnly false).
test('tileSetReadOnly: the kernel\'s never; a silo\'s unless readOnly is exactly false', () => {
    const cases = [
        ['', undefined, false],
        ['', true, false],
        ['', false, false],
        ['', null, false],
        ['coelba.local', undefined, true],
        ['coelba.local', null, true],
        ['coelba.local', true, true],
        ['coelba.local', false, false],
        ['coelba.local', 0, true],
        ['coelba.local', 'false', true]
    ];
    for (const [key, readOnly, expected] of cases)
        assert.equal(tileSetReadOnly(key, readOnly), expected, `${JSON.stringify(key)} / ${String(readOnly)}`);
});

test('createTileSet: a silo\'s set starts read-only, the kernel\'s editable, whatever showTileLayers says later', () => {
    assert.equal(createTileSet({}, 'coelba.local', 'https://gw/silos/coelba.local/tiles/style.json', null).readOnly, true);
    assert.equal(createTileSet({}, '', 'https://gw/tiles/style.json', null).readOnly, false);
    const silo = createTileSet({}, 'coelba.local', null, null);
    silo.readOnly = tileSetReadOnly(silo.key, false);
    assert.equal(silo.readOnly, false, 'an editable show makes it editable');
    silo.readOnly = tileSetReadOnly(silo.key, undefined);
    assert.equal(silo.readOnly, true, 'a later show without the flag makes it read-only again');
});

test('a hidden set takes every layer off, the raster one too; a shown set only its hidden types', () => {
    const vector = { id: 'geoassets-t-point', type: 'circle', source: 'geoassets', 'source-layer': 't' };
    const raster = { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' };
    const set = createTileSet({}, '', null, null);
    assert.equal(isTileLayerOff(set, vector, new Set()), true);
    assert.equal(isTileLayerOff(set, raster, new Set()), true);
    set.tilesHidden = false;
    assert.equal(isTileLayerOff(set, vector, new Set()), false);
    assert.equal(isTileLayerOff(set, raster, new Set(['t'])), false);
    assert.equal(isTileLayerOff(set, vector, new Set(['t'])), true);
});

test('wmsTokenScope: the GetMap URL without its query; the kernel\'s WMS tiles get its token, its /tiles/ do not', () => {
    assert.equal(wmsTokenScope('https://gw/wms'), 'https://gw/wms');
    assert.equal(wmsTokenScope('https://gw/wms?map=x'), 'https://gw/wms');
    assert.equal(wmsTokenScope('not a url'), null);

    const kernel = { tokenScope: tokenScopeOf('https://gw/tiles/style.json') };
    const wms = { tokenScope: wmsTokenScope('https://gw/wms') };
    const tile = wmsTileUrl('https://gw/wms', {}).replace('{bbox-epsg-3857}', '0,0,1,1');
    assert.ok(tile.includes('SRS=EPSG%3A3857'));
    assert.equal(tokenSetFor([kernel, wms], tile), wms);
    assert.equal(tokenSetFor([kernel, wms], 'https://gw/tiles/assets/v/1/2/3.mvt'), kernel);
    assert.equal(tokenSetFor([kernel, wms], 'https://elsewhere/wms?SERVICE=WMS'), null);
});

// ─── Project layer scope (XD01-503) ──────────────────────────────────────────────────────────────────────────────────

const eq = (attribute, value) => ({ attribute, operator: 'equals', value });
const get = a => ['get', a];
const numericGuard = a => ['all', ['has', a], ['!=', get(a), ''], ['==', ['to-number', get(a), 0], ['to-number', get(a), 1]]];
const noScope = { layer: null, rules: [], scheme: null };
const colorRow = { prop: 'line-color', value: s => s.color, cls: 'color' };
const widthRow = { prop: 'line-width', value: s => s.weight };

test('a resolved style carries the scope\'s hidden and interactive flags; the default ones are false and true', () => {
    const f = { properties: { assetTypeId: 't' } };
    const plain = effectiveStyle(f, null, { color: '#abcdef' });
    assert.equal(plain.hidden, false);
    assert.equal(plain.interactive, true);
    const scoped = effectiveStyle(f, null, { color: '#abcdef', hidden: true, interactive: false });
    assert.equal(scoped.hidden, true);
    assert.equal(scoped.interactive, false);
    assert.equal(effectiveStyle(f, null, { color: '#abcdef', hidden: 'yes', interactive: 0 }).hidden, false, 'only true hides');
    assert.equal(effectiveStyle(f, null, { color: '#abcdef', interactive: 0 }).interactive, true, 'only false disables');
});

test('a non-interactive source feature is marked __unselectable; an interactive one is not', () => {
    const feature = { id: 1, geometry: null, properties: { assetTypeId: 't' } };
    assert.equal(toSourceFeature(feature, { color: '#111111', interactive: false }).properties.__unselectable, true);
    assert.equal('__unselectable' in toSourceFeature(feature, { color: '#111111', interactive: true }).properties, false);
    assert.equal('__unselectable' in toSourceFeature(feature, { color: '#111111' }).properties, false);
});

test('numericValue reads a number as .NET\'s invariant double.TryParse does, finite only', () => {
    assert.equal(numericValue(5), 5);
    assert.equal(numericValue(-0.5), -0.5);
    assert.equal(numericValue(' 12.5 '), 12.5);
    assert.equal(numericValue('1e3'), 1000);
    assert.equal(numericValue('2.5E-1'), 0.25);
    assert.equal(numericValue('.5'), 0.5);
    assert.equal(numericValue('5.'), 5);
    assert.equal(numericValue('+3'), 3);
    assert.equal(numericValue('-3'), -3);
    for (const bad of ['', '  ', 'abc', '1,5', '0x10', '1 2', 'Infinity', 'NaN', NaN, Infinity, -Infinity, null, undefined, true, {}, []])
        assert.equal(numericValue(bad), undefined, `${String(bad)} is not a number`);
});

test('styleOffset: [x, y] with a missing side 0, undefined when neither is set', () => {
    assert.deepEqual(styleOffset({ offsetX: 2, offsetY: -3 }), [2, -3]);
    assert.deepEqual(styleOffset({ offsetX: 2 }), [2, 0]);
    assert.deepEqual(styleOffset({ offsetY: -3 }), [0, -3]);
    assert.equal(styleOffset({}), undefined);
    assert.equal(styleOffset(null), undefined);
    assert.equal(styleOffset(undefined), undefined);
    assert.equal(styleOffset({ offsetX: NaN, offsetY: '4' }), undefined, 'non-finite and text values are not offsets');
});

test('styleRotation: the field read as a number with the angle (else 0) as fallback, else the angle, else undefined', () => {
    assert.equal(styleRotation({ rotationAngle: 45 }), 45);
    assert.deepEqual(styleRotation({ rotationField: 'heading' }),
        ['case', ['has', 'heading'], ['to-number', get('heading'), 0], 0]);
    assert.deepEqual(styleRotation({ rotationField: 'heading', rotationAngle: 30 }),
        ['case', ['has', 'heading'], ['to-number', get('heading'), 30], 30]);
    assert.equal(styleRotation({ rotationField: '   ', rotationAngle: 15 }), 15, 'a blank field is no field');
    assert.equal(styleRotation({}), undefined);
    assert.equal(styleRotation(null), undefined);
    assert.equal(styleRotation({ rotationAngle: Infinity }), undefined);
});

test('tileSetScopeOf: the entry of a tile set key, silo domains matched in lower case; null when none', () => {
    const kernel = { tenantDomain: '', layers: [] };
    const nullDomain = { tenantDomain: null, layers: [] };
    const silo = { tenantDomain: 'COELBA.local', layers: [] };
    const payload = { tileSets: [silo, kernel] };
    assert.equal(tileSetScopeOf(payload, ''), kernel);
    assert.equal(tileSetScopeOf(payload, 'coelba.local'), silo);
    assert.equal(tileSetScopeOf(payload, 'other.local'), null);
    assert.equal(tileSetScopeOf({ tileSets: [nullDomain] }, ''), nullDomain, 'a null domain is the kernel\'s');
    assert.equal(tileSetScopeOf({ tileSets: [{ tenantDomain: 'not a domain!' }] }, ''), null, 'an invalid domain is never the kernel\'s');
    assert.equal(tileSetScopeOf(null, ''), null);
    assert.equal(tileSetScopeOf({}, ''), null);
    assert.equal(tileSetScopeOf({ tileSets: [null] }, ''), null);
});

test('typeScopeOf: an asset type\'s override, rules in their order and scheme, ids matched ignoring case', () => {
    const r1 = { assetTypeId: 'ABC', ruleId: '1' }, r2 = { assetTypeId: 'other', ruleId: '2' }, r3 = { assetTypeId: 'abc', ruleId: '3' };
    const scope = {
        layers: [{ layerId: 'other' }, { layerId: 'Abc', visible: true }, { layerId: 'abc', visible: false }],
        rules: [r1, r2, r3],
        classifications: [{ assetTypeId: 'ABC', fieldName: 'f' }, { assetTypeId: 'abc', fieldName: 'g' }]
    };
    const typeScope = typeScopeOf(scope, 'abc');
    assert.equal(typeScope.layer, scope.layers[1], 'the first override wins');
    assert.deepEqual(typeScope.rules, [r1, r3]);
    assert.equal(typeScope.scheme.fieldName, 'f');
    assert.deepEqual(typeScopeOf(scope, 'none'), noScope);
    assert.deepEqual(typeScopeOf(null, 'abc'), noScope);
});

test('ruleConditionExpression: each operator as the tile style compiles it; an unusable one matches nothing', () => {
    assert.deepEqual(ruleConditionExpression(eq('a', 'x')), ['==', get('a'), 'x']);
    assert.deepEqual(ruleConditionExpression({ attribute: 'a', operator: 'notEquals', value: 'x' }),
        ['all', ['has', 'a'], ['!=', get('a'), 'x']]);
    assert.deepEqual(ruleConditionExpression({ attribute: 'a', operator: 'greaterThanOrEqual', value: '10' }),
        [...numericGuard('a'), ['>=', ['to-number', get('a'), 0], 10]]);
    assert.deepEqual(ruleConditionExpression({ attribute: 'a', operator: 'lessThanOrEqual', value: ' 2.5 ' }),
        [...numericGuard('a'), ['<=', ['to-number', get('a'), 0], 2.5]]);
    assert.equal(ruleConditionExpression({ attribute: 'a', operator: 'greaterThanOrEqual', value: 'abc' }), false);
    assert.equal(ruleConditionExpression({ attribute: 'a', operator: 'never', value: 'x' }), false);
    assert.equal(ruleConditionExpression(undefined), false);
});

test('ruleExpression: true without conditions, the one condition, else all of them', () => {
    assert.equal(ruleExpression({ conditions: [] }), true);
    assert.equal(ruleExpression({}), true);
    assert.equal(ruleExpression(null), true);
    assert.deepEqual(ruleExpression({ conditions: [eq('a', 'x')] }), ['==', get('a'), 'x']);
    assert.deepEqual(ruleExpression({ conditions: [eq('a', 'x'), eq('b', 'y')] }),
        ['all', ['==', get('a'), 'x'], ['==', get('b'), 'y']]);
});

test('ruleMatchExpression: a rule\'s features are those of its conditions that no earlier rule took', () => {
    const rules = [{ conditions: [eq('a', 'x')] }, { conditions: [eq('b', 'y')] }, { conditions: [] }];
    assert.deepEqual(ruleMatchExpression(rules, 0), ['==', get('a'), 'x']);
    assert.deepEqual(ruleMatchExpression(rules, 1), ['all', ['==', get('b'), 'y'], ['!', ['==', get('a'), 'x']]]);
    assert.deepEqual(ruleMatchExpression(rules, 2),
        ['all', true, ['!', ['==', get('a'), 'x']], ['!', ['==', get('b'), 'y']]]);
});

test('classExpression: a unique value compares text; a range is [min, max) with the last class\'s max inclusive', () => {
    const unique = { fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'a' }, { value: 5 }, { value: null }] };
    assert.deepEqual(classExpression(unique, 0), ['all', ['has', 'f'], ['==', ['to-string', get('f')], 'a']]);
    assert.deepEqual(classExpression(unique, 1), ['all', ['has', 'f'], ['==', ['to-string', get('f')], '5']]);
    assert.equal(classExpression(unique, 2), false, 'a unique class without a value matches nothing');

    const range = { fieldName: 'f', method: 'equalInterval', classes: [{ min: 0, max: 10 }, { min: 10, max: 20 }] };
    const number = ['to-number', get('f'), 0];
    assert.deepEqual(classExpression(range, 0), [...numericGuard('f'), ['>=', number, 0], ['<', number, 10]]);
    assert.deepEqual(classExpression(range, 1), [...numericGuard('f'), ['>=', number, 10], ['<=', number, 20]]);
    assert.deepEqual(classExpression({ ...range, method: 'quantiles' }, 1), [...numericGuard('f'), ['>=', number, 10], ['<=', number, 20]]);

    assert.equal(classExpression({ fieldName: 'f', method: 'equalInterval', classes: [{ min: 0 }] }, 0), false, 'no max');
    assert.equal(classExpression({ fieldName: 'f', method: 'equalInterval', classes: [{ max: 1 }] }, 0), false, 'no min');
    assert.equal(classExpression(range, 5), false, 'no such class');
    assert.equal(classExpression({ ...range, fieldName: '' }, 0), false, 'no field');
    assert.equal(classExpression(null, 0), false);
});

test('ruleConditionHolds: as .NET\'s LayerResolver — a missing attribute holds nothing, ordering compares numbers', () => {
    assert.equal(ruleConditionHolds(eq('a', 'x'), { a: 'x' }), true);
    assert.equal(ruleConditionHolds(eq('a', 'x'), { a: 'X' }), false, 'ordinal');
    assert.equal(ruleConditionHolds(eq('a', '5'), { a: 5 }), true, 'a tile number is compared as text');
    assert.equal(ruleConditionHolds(eq('a', 'x'), {}), false);
    assert.equal(ruleConditionHolds(eq('a', 'x'), { a: null }), false);
    assert.equal(ruleConditionHolds(eq('a', 'x'), null), false);

    const ne = { attribute: 'a', operator: 'notEquals', value: 'x' };
    assert.equal(ruleConditionHolds(ne, { a: 'y' }), true);
    assert.equal(ruleConditionHolds(ne, { a: 'x' }), false);
    assert.equal(ruleConditionHolds(ne, {}), false, 'notEquals needs the attribute');

    const ge = { attribute: 'a', operator: 'greaterThanOrEqual', value: '10' };
    const le = { attribute: 'a', operator: 'lessThanOrEqual', value: '10' };
    assert.equal(ruleConditionHolds(ge, { a: '10' }), true);
    assert.equal(ruleConditionHolds(ge, { a: '10.5' }), true);
    assert.equal(ruleConditionHolds(ge, { a: '9' }), false, 'numeric, not text ordering');
    assert.equal(ruleConditionHolds(ge, { a: 'abc' }), false);
    assert.equal(ruleConditionHolds(le, { a: '9' }), true);
    assert.equal(ruleConditionHolds(le, { a: 10 }), true);
    assert.equal(ruleConditionHolds(le, { a: '11' }), false);
    assert.equal(ruleConditionHolds({ ...ge, value: 'abc' }, { a: '11' }), false);
    assert.equal(ruleConditionHolds({ attribute: 'a', operator: 'never', value: 'x' }, { a: 'x' }), false);
});

test('matchedRuleIndex: the first rule whose conditions all hold; a rule without conditions takes everything', () => {
    const rules = [
        { conditions: [eq('a', 'x'), eq('b', 'y')] },
        { conditions: [eq('a', 'x')] },
        { conditions: [] }
    ];
    assert.equal(matchedRuleIndex(rules, { a: 'x', b: 'y' }), 0);
    assert.equal(matchedRuleIndex(rules, { a: 'x', b: 'z' }), 1, 'every condition must hold');
    assert.equal(matchedRuleIndex(rules, { a: 'q' }), 2);
    assert.equal(matchedRuleIndex(rules.slice(0, 2), { a: 'q' }), -1);
    assert.equal(matchedRuleIndex([], { a: 'x' }), -1);
    assert.equal(matchedRuleIndex(null, { a: 'x' }), -1);
});

test('classIndexOf: unique values by text, ranges half-open with the last inclusive, non-numbers in none', () => {
    const unique = { fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'a' }, { value: '5' }, { value: null }] };
    assert.equal(classIndexOf(unique, { f: 'a' }), 0);
    assert.equal(classIndexOf(unique, { f: 5 }), 1);
    assert.equal(classIndexOf(unique, { f: 'A' }), -1, 'ordinal');
    assert.equal(classIndexOf(unique, { f: 'zzz' }), -1);
    assert.equal(classIndexOf(unique, {}), -1);
    assert.equal(classIndexOf(unique, { f: null }), -1);

    const range = { fieldName: 'f', method: 'equalInterval', classes: [{ min: 0, max: 10 }, { min: 10, max: 20 }] };
    assert.equal(classIndexOf(range, { f: '0' }), 0);
    assert.equal(classIndexOf(range, { f: 9.999 }), 0);
    assert.equal(classIndexOf(range, { f: '10' }), 1, 'a bound belongs to the class it starts');
    assert.equal(classIndexOf(range, { f: '20' }), 1, 'the last class\'s max is inclusive');
    assert.equal(classIndexOf(range, { f: '20.001' }), -1);
    assert.equal(classIndexOf(range, { f: '-1' }), -1);
    assert.equal(classIndexOf(range, { f: '1e1' }), 1);
    assert.equal(classIndexOf(range, { f: 'abc' }), -1);
    assert.equal(classIndexOf(range, { f: '' }), -1);
    assert.equal(classIndexOf({ ...range, classes: [{ min: 0 }, { min: 10, max: 20 }] }, { f: '5' }), -1, 'a class without bounds takes nothing');
    assert.equal(classIndexOf(range, null), -1);
});

test('graduatedSize: the class radius between minSize and maxSize in legend order; undefined without both', () => {
    const scheme = { minSize: 4, maxSize: 12, classes: [{}, {}, {}] };
    assert.equal(graduatedSize(scheme, 0), 4);
    assert.equal(graduatedSize(scheme, 1), 8);
    assert.equal(graduatedSize(scheme, 2), 12);
    assert.equal(graduatedSize({ minSize: 4, maxSize: 12, classes: [{}] }, 0), 4, 'one class is the minimum');
    assert.equal(graduatedSize({ minSize: 4, maxSize: 12, classes: [] }, 0), 4);
    assert.equal(graduatedSize({ minSize: 4, classes: [{}, {}] }, 1), undefined);
    assert.equal(graduatedSize({ maxSize: 12, classes: [{}, {}] }, 1), undefined);
    assert.equal(graduatedSize(null, 0), undefined);
});

test('combineFilters: both must hold; either alone is itself; neither is null', () => {
    const base = ['==', get('a'), 'x'], extra = ['!', ['==', get('b'), 'y']];
    assert.deepEqual(combineFilters(base, extra), ['all', base, extra]);
    assert.equal(combineFilters(base, null), base);
    assert.equal(combineFilters(null, extra), extra);
    assert.equal(combineFilters(undefined, extra), extra);
    assert.equal(combineFilters(null, null), null);
    assert.equal(combineFilters(undefined, undefined), null);
});

test('scopeVisibilityFilter: no feature of a hidden rule (first-match) or hidden class; null when nothing is hidden', () => {
    const r0 = { conditions: [eq('a', 'x')], visible: true }, r1 = { conditions: [eq('b', 'y')], visible: false };
    const scheme = { fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'p', visible: true }, { value: 'q', visible: false }] };
    assert.equal(scopeVisibilityFilter(noScope), null);
    assert.equal(scopeVisibilityFilter({ layer: null, rules: [r0], scheme: { ...scheme, classes: [scheme.classes[0]] } }), null);
    assert.equal(scopeVisibilityFilter(null), null);

    const hiddenRule = ['!', ['all', ['==', get('b'), 'y'], ['!', ['==', get('a'), 'x']]]];
    assert.deepEqual(scopeVisibilityFilter({ layer: null, rules: [r0, r1], scheme: null }), hiddenRule);
    const hiddenClass = ['!', classExpression(scheme, 1)];
    assert.deepEqual(scopeVisibilityFilter({ layer: null, rules: [], scheme }), hiddenClass);
    assert.deepEqual(scopeVisibilityFilter({ layer: null, rules: [r0, r1], scheme }), ['all', hiddenRule, hiddenClass]);
});

test('scopedPropertyValue: nothing in scope is left as the style has it; a zoom curve is scoped per stop, another zoom expression is left', () => {
    const style = { color: '#f00' };
    assert.equal(scopedPropertyValue(colorRow, {}, noScope, '#123', false), undefined);
    const zoomed = ['interpolate', ['linear'], ['zoom'], 0, '#000', 10, '#fff'];
    assert.equal(scopedPropertyValue(colorRow, {}, { ...noScope, layer: { style } }, zoomed, false), '#f00');
    const stepped = ['step', ['zoom'], '#000', 10, '#fff'];
    assert.equal(scopedPropertyValue(colorRow, {}, { ...noScope, layer: { style } }, stepped, false), undefined);
    assert.equal(scopedPropertyValue(colorRow, {}, { ...noScope, layer: { style: null } }, '#123', false), undefined);
    assert.equal(scopedPropertyValue(widthRow, {}, { ...noScope, layer: { style } }, 2, false), undefined, 'the override sets no width');
});

test('overZoomStops: a plain value is mapped once; a zoom curve per stop, collapsed when equal; a step is not a curve', () => {
    const calls = [];
    assert.equal(overZoomStops(4, (v, i) => { calls.push([v, i]); return v * 2; }), 8);
    assert.deepEqual(calls, [[4, 0]]);
    const curve = ['interpolate', ['linear'], ['zoom'], 14, 2, 15, 3];
    const seen = [];
    assert.deepEqual(overZoomStops(curve, (v, i) => { seen.push([v, i]); return v + i; }), ['interpolate', ['linear'], ['zoom'], 14, 2, 15, 4]);
    assert.deepEqual(seen, [[2, 0], [3, 1]]);
    assert.equal(overZoomStops(curve, () => 7), 7);
    const step = ['step', ['zoom'], 1, 10, 3];
    assert.equal(overZoomStops(step, () => 'x'), 'x');
});

test('scopedPropertyValue: a point radius curve — untouched without scope, a constant Project radius collapses, a rule is per stop', () => {
    const radiusRow = { prop: 'circle-radius', value: s => (Number.isFinite(s.radius) ? s.radius : undefined), cls: 'size' };
    const curve = ['interpolate', ['linear'], ['zoom'], 14, 2, 15, 3, 17, 5, 19, 6];
    assert.equal(scopedPropertyValue(radiusRow, {}, noScope, curve, false), undefined);
    assert.equal(scopedPropertyValue(radiusRow, {}, { ...noScope, layer: { style: { radius: 7 } } }, curve, false), 7);
    const cond = [eq('a', 'x')];
    const result = scopedPropertyValue(radiusRow, {}, { ...noScope, rules: [{ conditions: cond, style: { radius: 9 } }] }, curve, false);
    const perStop = fallback => ['case', ['==', get('a'), 'x'], 9, fallback];
    assert.deepEqual(result, ['interpolate', ['linear'], ['zoom'], 14, perStop(2), 15, perStop(3), 17, perStop(5), 19, perStop(6)]);
});

test('scopedPropertyValue: the asset type\'s override replaces the value; on an aggregate layer only the rows it takes', () => {
    const typeScope = { ...noScope, layer: { style: { color: '#f00', weight: 5 } } };
    assert.equal(scopedPropertyValue(colorRow, {}, typeScope, '#123', false), '#f00');
    assert.equal(scopedPropertyValue(widthRow, {}, typeScope, 2, false), 5);
    assert.equal(scopedPropertyValue(widthRow, {}, typeScope, 2, true), undefined, 'an aggregate layer ignores a feature row');
    assert.equal(scopedPropertyValue({ ...colorRow, aggregate: true }, {}, typeScope, '#123', true), '#f00');
    const constant = { prop: 'line-translate', value: styleOffset, constant: true };
    assert.deepEqual(scopedPropertyValue(constant, {}, { ...noScope, layer: { style: { offsetX: 3 } } }, undefined, false), [3, 0]);
});

test('scopedPropertyValue: a rule\'s override applies to its features in rule order, over the type\'s value', () => {
    const rules = [
        { conditions: [eq('a', 'x')], style: { color: '#0f0' } },
        { conditions: [eq('a', 'y')], style: null }
    ];
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { ...noScope, rules }, '#123', false),
        ['case', ['==', get('a'), 'x'], '#0f0', ['==', get('a'), 'y'], '#123', '#123']);
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { ...noScope, rules }, undefined, false),
        ['case', ['==', get('a'), 'x'], '#0f0', ['==', get('a'), 'y'], '#000000', '#000000'], 'the spec default as fallback');
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { layer: { style: { color: '#f00' } }, rules: [rules[0]], scheme: null }, '#123', false),
        ['case', ['==', get('a'), 'x'], '#0f0', '#f00'], 'the type\'s override is the fallback');
    assert.equal(scopedPropertyValue(colorRow, {}, { ...noScope, rules }, '#123', true), undefined, 'not on an aggregate layer');
    const constant = { prop: 'line-translate', value: styleOffset, constant: true };
    assert.equal(scopedPropertyValue(constant, {}, { ...noScope, rules: [{ conditions: [], style: { offsetX: 3 } }] }, undefined, false),
        undefined, 'a constant property is never per rule');
});

test('scopedPropertyValue: reordered rules recolor by their layer\'s color, a feature\'s own layer still winning', () => {
    const rules = [
        { conditions: [eq('a', 'x')], priorityChanged: true, layerColor: '#aaa' },
        { conditions: [eq('a', 'y')], priorityChanged: true, layerColor: null }
    ];
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { ...noScope, rules }, '#123', false),
        ['case', ['has', 'layerId'], '#123', ['case', ['==', get('a'), 'x'], '#aaa', ['==', get('a'), 'y'], '#123', '#123']]);
    assert.equal(scopedPropertyValue(widthRow, {}, { ...noScope, rules }, 2, false), undefined, 'only a color follows the order');
    assert.equal(scopedPropertyValue(colorRow, {}, { ...noScope, rules: rules.map(r => ({ ...r, priorityChanged: false })) }, '#123', false),
        undefined);
});

test('scopedPropertyValue: a class\'s color, or graduated size, wraps everything before it', () => {
    const scheme = { fieldName: 'f', method: 'uniqueValues', minSize: 4, maxSize: 12,
        classes: [{ value: 'a', color: '#a00' }, { value: 'b', color: '' }, { value: 'c', color: '#c00' }] };
    const c = i => classExpression(scheme, i);
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { ...noScope, scheme }, '#123', false),
        ['case', c(0), '#a00', c(1), '#123', c(2), '#c00', '#123']);

    const radiusRow = { prop: 'circle-radius', value: s => s.radius, cls: 'size' };
    assert.deepEqual(scopedPropertyValue(radiusRow, {}, { ...noScope, scheme }, 5, false), ['case', c(0), 4, c(1), 8, c(2), 12, 5]);
    assert.equal(scopedPropertyValue(radiusRow, {}, { ...noScope, scheme: { ...scheme, minSize: null } }, 5, false), undefined,
        'no size range, no graduated size');
    assert.equal(scopedPropertyValue(widthRow, {}, { ...noScope, scheme }, 2, false), undefined, 'a class sets only color and size');

    const rules = [{ conditions: [eq('a', 'x')], style: { color: '#0f0' } }];
    assert.deepEqual(scopedPropertyValue(colorRow, {}, { layer: { style: { color: '#f00' } }, rules, scheme }, '#123', false),
        ['case', c(0), '#a00', c(1), ['case', ['==', get('a'), 'x'], '#0f0', '#f00'], c(2), '#c00',
            ['case', ['==', get('a'), 'x'], '#0f0', '#f00']]);
});

const tileLayer = (id, sourceLayer, type = 'circle', source = 'geoassets', extra = {}) =>
    ({ id, type, source, 'source-layer': sourceLayer, paint: {}, ...extra });

test('tileLayerOrder: by kind (fill, outline, line, point, aggregate), then sortOrder (higher above), then the style\'s order', () => {
    const layers = [
        tileLayer('A-point', 'A'), tileLayer('b-fill', 'b', 'fill'), tileLayer('A-fill', 'A', 'fill'), tileLayer('b-point', 'b'),
        { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' }, tileLayer('b-aggregate', 'b'),
        tileLayer('x-outline', 'x', 'line'), tileLayer('x-line', 'x', 'line'), tileLayer('x-other', 'x'),
        tileLayer('k-fill', 'k', 'fill', 'geoassets-source-mvt-k')
    ];
    assert.deepEqual(tileLayerOrder(layers, '', null),
        ['b-fill', 'A-fill', 'x-outline', 'x-line', 'A-point', 'b-point', 'b-aggregate', 'x-other']);
    assert.deepEqual(tileLayerOrder(layers, '', new Map([['a', 3]])),
        ['b-fill', 'A-fill', 'x-outline', 'x-line', 'b-point', 'A-point', 'b-aggregate', 'x-other'], 'sortOrders are keyed in lower case');
    assert.deepEqual(tileLayerOrder(layers, '', new Map([['b', 3], ['a', 1]])),
        ['A-fill', 'b-fill', 'x-outline', 'x-line', 'A-point', 'b-point', 'b-aggregate', 'x-other']);
    assert.deepEqual(tileLayerOrder(layers, '', new Map([['b', -1]])),
        ['b-fill', 'A-fill', 'x-outline', 'x-line', 'b-point', 'A-point', 'b-aggregate', 'x-other'], 'a negative order goes below');
    assert.deepEqual(tileLayerOrder(layers, 'coelba.local', null), [], 'the kernel\'s layers are not a silo\'s');
    assert.deepEqual(tileLayerOrder(null, '', null), []);

    const silo = [tileLayer('geoassets-silo:coelba.local/a-point', 'a', 'circle', 'geoassets-silo:coelba.local/geoassets'),
        tileLayer('geoassets-silo:coelba.local/a-fill', 'a', 'fill', 'geoassets-silo:coelba.local/geoassets')];
    assert.deepEqual(tileLayerOrder([...layers, ...silo], 'coelba.local', null),
        ['geoassets-silo:coelba.local/a-fill', 'geoassets-silo:coelba.local/a-point']);
});

test('tileLayerOrder is stable: equal kinds and orders keep the style\'s order', () => {
    const layers = ['p', 'q', 'r', 's'].map(t => tileLayer(`${t}-point`, t));
    assert.deepEqual(tileLayerOrder(layers, '', new Map([['p', 1], ['q', 1], ['r', 1], ['s', 1]])), ['p-point', 'q-point', 'r-point', 's-point']);
    assert.deepEqual(tileLayerOrder(layers, '', new Map([['s', 1], ['q', 1]])), ['p-point', 'r-point', 'q-point', 's-point']);
});

test('isTileFeatureUnselectable: the type\'s override, the first matched rule, or the class says so', () => {
    const scope = {
        layers: [{ layerId: 'LOCKED', selectable: false }, { layerId: 't', selectable: true }],
        rules: [
            { assetTypeId: 't', conditions: [eq('a', 'x')], selectable: true },
            { assetTypeId: 't', conditions: [eq('a', 'x')], selectable: false },
            { assetTypeId: 't', conditions: [eq('a', 'y')], selectable: false }
        ],
        classifications: [{ assetTypeId: 't', fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'p', selectable: false }, { value: 'q' }] }]
    };
    assert.equal(isTileFeatureUnselectable(scope, 'locked', {}), true, 'ids ignore case');
    assert.equal(isTileFeatureUnselectable(scope, 't', { a: 'x' }), false, 'the first matched rule decides');
    assert.equal(isTileFeatureUnselectable(scope, 't', { a: 'y' }), true);
    assert.equal(isTileFeatureUnselectable(scope, 't', { f: 'p' }), true);
    assert.equal(isTileFeatureUnselectable(scope, 't', { f: 'q' }), false);
    assert.equal(isTileFeatureUnselectable(scope, 't', null), false);
    assert.equal(isTileFeatureUnselectable(scope, 'other', { a: 'y', f: 'p' }), false, 'another type\'s rules and classes');
    assert.equal(isTileFeatureUnselectable(null, 'locked', {}), false);
    assert.equal(isTileFeatureUnselectable(scope, '', {}), false);
});

const kernelTileLayers = () => [
    tileLayer('a-fill', 'a', 'fill', 'geoassets', { paint: { 'fill-color': '#111', 'fill-opacity': 0.3 } }),
    tileLayer('a-point', 'a', 'circle', 'geoassets', { paint: { 'circle-color': '#111', 'circle-radius': 4 } }),
    tileLayer('b-point', 'b', 'circle', 'geoassets', { paint: { 'circle-color': '#222' } }),
    tileLayer('a-aggregate', 'a', 'circle', 'geoassets', { paint: { 'circle-color': '#111', 'circle-radius': ['interpolate', ['linear'], ['get', 'count'], 1, 4, 100, 10] } })
];
const siloSource = 'geoassets-silo:coelba.local/geoassets';
const siloTileLayers = () => [
    tileLayer('geoassets-silo:coelba.local/a-point', 'a', 'circle', siloSource, { paint: { 'circle-color': '#333' } }),
    tileLayer('geoassets-silo:coelba.local/b-point', 'b', 'circle', siloSource, { paint: { 'circle-color': '#444' } })
];

test('compileTileSetScope: no scope compiles to nothing but the style\'s own order', () => {
    const plan = compileTileSetScope(null, kernelTileLayers(), '');
    assert.equal(plan.hiddenTypes.size, 0);
    assert.equal(plan.layers.size, 0);
    assert.equal(plan.unselectable, null);
    assert.deepEqual(plan.order, ['a-fill', 'a-point', 'b-point', 'a-aggregate']);
});

test('compileTileSetScope: hidden types in lower case, sort orders (first wins), only the layers the scope changes', () => {
    const scope = {
        tenantDomain: '',
        layers: [
            { layerId: 'A', visible: true, sortOrder: 0, style: { color: '#f00', radius: 9 } },
            { layerId: 'B', visible: false, sortOrder: -5 },
            { layerId: 'b', visible: true, sortOrder: 2 }
        ],
        rules: [], classifications: []
    };
    const plan = compileTileSetScope(scope, kernelTileLayers(), '');
    assert.deepEqual([...plan.hiddenTypes], ['b']);
    assert.deepEqual(plan.order, ['a-fill', 'b-point', 'a-point', 'a-aggregate'], 'b\'s first sortOrder (-5) puts it below a');
    assert.deepEqual([...plan.layers.keys()].sort(), ['a-aggregate', 'a-fill', 'a-point']);
    assert.deepEqual(plan.layers.get('a-point'), {
        filter: null,
        paint: { 'circle-color': '#f00', 'circle-stroke-color': '#f00', 'circle-radius': 9 },
        layout: {}
    });
    assert.deepEqual(plan.layers.get('a-fill').paint, { 'fill-color': '#f00' });
    assert.deepEqual(plan.layers.get('a-aggregate').paint, { 'circle-color': '#f00', 'circle-stroke-color': '#f00' },
        'an aggregate takes the type\'s color, not its radius');
    assert.equal(plan.unselectable, null);
});

test('compileTileSetScope: hidden rules and classes filter the feature layers, never the aggregate', () => {
    const scope = {
        tenantDomain: '',
        layers: [],
        rules: [{ assetTypeId: 'a', conditions: [eq('k', 'v')], visible: false, selectable: true }],
        classifications: []
    };
    const plan = compileTileSetScope(scope, kernelTileLayers(), '');
    assert.deepEqual(plan.layers.get('a-point').filter, ['!', ['==', get('k'), 'v']]);
    assert.deepEqual(plan.layers.get('a-fill').filter, ['!', ['==', get('k'), 'v']]);
    assert.equal(plan.layers.has('a-aggregate'), false);
    assert.equal(plan.layers.has('b-point'), false);
});

test('compileTileSetScope: an unselectable entry registers a predicate for hitTest', () => {
    const scope = {
        tenantDomain: '',
        layers: [{ layerId: 'b', visible: true, selectable: false }],
        rules: [], classifications: []
    };
    const plan = compileTileSetScope(scope, kernelTileLayers(), '');
    assert.equal(typeof plan.unselectable, 'function');
    assert.equal(plan.unselectable('b', {}), true);
    assert.equal(plan.unselectable('a', {}), false);

    const byClass = compileTileSetScope({ tenantDomain: '', layers: [], rules: [],
        classifications: [{ assetTypeId: 'a', fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'p', selectable: false, color: '' }] }] },
    kernelTileLayers(), '');
    assert.equal(byClass.unselectable('a', { f: 'p' }), true);
    assert.equal(byClass.unselectable('a', { f: 'q' }), false);
});

test('compileTileSetScope: tenant isolation — a silo\'s scope never touches the kernel\'s set, and the kernel\'s never a silo\'s', () => {
    const payload = {
        tileSets: [
            { tenantDomain: 'COELBA.local', layers: [{ layerId: 'b', visible: false, style: { color: '#0f0' } }], rules: [], classifications: [] },
            { tenantDomain: '', layers: [{ layerId: 'a', visible: false, style: { color: '#f00' } }], rules: [], classifications: [] }
        ]
    };
    const layers = [...kernelTileLayers(), ...siloTileLayers()];

    const kernel = compileTileSetScope(tileSetScopeOf(payload, ''), layers, '');
    assert.deepEqual([...kernel.hiddenTypes], ['a']);
    assert.ok([...kernel.layers.keys()].every(id => !id.startsWith('geoassets-silo:')), 'only the kernel\'s layers');
    assert.equal(kernel.layers.get('b-point'), undefined);

    const silo = compileTileSetScope(tileSetScopeOf(payload, 'coelba.local'), layers, 'coelba.local');
    assert.deepEqual([...silo.hiddenTypes], ['b']);
    assert.deepEqual([...silo.layers.keys()], ['geoassets-silo:coelba.local/b-point']);
    assert.deepEqual(silo.layers.get('geoassets-silo:coelba.local/b-point').paint, { 'circle-color': '#0f0', 'circle-stroke-color': '#0f0' });
    assert.deepEqual(silo.order, ['geoassets-silo:coelba.local/a-point', 'geoassets-silo:coelba.local/b-point']);

    const kernelOnly = { tileSets: [payload.tileSets[1]] };
    const untouched = compileTileSetScope(tileSetScopeOf(kernelOnly, 'coelba.local'), layers, 'coelba.local');
    assert.equal(untouched.hiddenTypes.size, 0, 'a kernel-only scope hides nothing of the silo');
    assert.equal(untouched.layers.size, 0);

    const siloOnly = { tileSets: [payload.tileSets[0]] };
    const kernelUntouched = compileTileSetScope(tileSetScopeOf(siloOnly, ''), layers, '');
    assert.equal(kernelUntouched.hiddenTypes.size, 0, 'a silo-only scope hides nothing of the kernel');
    assert.equal(kernelUntouched.layers.size, 0);
});

test('a tile layer of a type the set\'s scope hides is off, its id matched in lower case', () => {
    const set = createTileSet({}, '', null, null);
    set.tilesHidden = false;
    const layer = { id: 'ABC-point', type: 'circle', source: 'geoassets', 'source-layer': 'ABC' };
    assert.equal(isTileLayerOff(set, layer, new Set()), false);
    set.scopePlan = compileTileSetScope({ layers: [{ layerId: 'abc', visible: false }] }, [layer], '');
    assert.equal(isTileLayerOff(set, layer, new Set()), true);
    assert.equal(isTileLayerOff(set, { id: 'geoassets-raster', type: 'raster', source: 'geoassets-raster' }, new Set()), false);
    set.scopePlan = null;
    assert.equal(isTileLayerOff(set, layer, new Set()), false, 'no scope, nothing hidden');
});

// Parity with .NET (tests/GeoAssets.Shared.Tests/Services/LayerScope/ProjectLayerScopeStylesTests.cs and
// tests/GeoAssets.Core.Tests/Services/LayerResolverMatchingRuleTests.cs): the same tables, the same answers.
const PARITY_RANGE = { fieldName: 'v', method: 'equalInterval', classes: [{ min: 0, max: 10 }, { min: 10, max: 20 }, { min: 20, max: 30 }] };
const PARITY_RANGE_CASES = [['0', 0], ['9.99', 0], ['10', 1], ['19.5', 1], ['20', 2], ['30', 2], ['30.01', -1], ['-0.1', -1],
    ['1e1', 1], [' 15 ', 1], ['abc', -1], ['', -1], ['1,5', -1]];
const PARITY_UNIQUE = { fieldName: 'v', method: 'uniqueValues', classes: [{ value: 'A' }, { value: 'b' }, { value: '' }] };
const PARITY_UNIQUE_CASES = [['A', 0], ['a', -1], ['b', 1], ['', 2], ['c', -1]];
const PARITY_RULES = [
    { conditions: [{ attribute: 'kind', operator: 'equals', value: 'pole' }, { attribute: 'height', operator: 'greaterThanOrEqual', value: '10' }] },
    { conditions: [{ attribute: 'kind', operator: 'equals', value: 'pole' }] },
    { conditions: [{ attribute: 'kind', operator: 'notEquals', value: 'pole' }, { attribute: 'height', operator: 'lessThanOrEqual', value: '5' }] }
];
const PARITY_RULE_CASES = [
    [{ kind: 'pole', height: '12' }, 0], [{ kind: 'pole', height: '9' }, 1], [{ kind: 'pole', height: 'tall' }, 1],
    [{ kind: 'pole' }, 1], [{ kind: 'tower', height: '5' }, 2], [{ kind: 'tower', height: '6' }, -1], [{ height: '1' }, -1], [{}, -1]
];

test('parity: classIndexOf answers as .NET\'s ProjectLayerScopeStyles.ClassIndexOf', () => {
    for (const [value, expected] of PARITY_RANGE_CASES) assert.equal(classIndexOf(PARITY_RANGE, { v: value }), expected, `range ${JSON.stringify(value)}`);
    for (const [value, expected] of PARITY_UNIQUE_CASES) assert.equal(classIndexOf(PARITY_UNIQUE, { v: value }), expected, `unique ${JSON.stringify(value)}`);
});

test('parity: matchedRuleIndex answers as .NET\'s LayerResolver.MatchingRule (rules already in priority order)', () => {
    for (const [properties, expected] of PARITY_RULE_CASES)
        assert.equal(matchedRuleIndex(PARITY_RULES, properties), expected, JSON.stringify(properties));
});

// ─── Labels (XD01-505) ───────────────────────────────────────────────────────────────────────────────────────────────

const POINT_GEOMETRY = ['Point', 'MultiPoint', 'Polygon', 'MultiPolygon'];
const LINE_GEOMETRY = ['LineString', 'MultiLineString'];
const labelFilter = (geometry, field) => ['all', ['!', ['has', 'count']], ['in', ['geometry-type'], ['literal', geometry]], ['has', field]];

test('labels: the font stack is the committed glyphs\' directory, under GeoAssets.Shared\'s static assets', () => {
    assert.equal(LABEL_FONT_STACK, 'DejaVuSans-Regular');
    assert.equal(GLYPHS_PATH, '_content/GeoAssets.Shared/glyphs/');
    assert.deepEqual({ ...LABEL_DEFAULTS }, { fontSize: 12, textColor: '#000000', haloColor: '#ffffff', haloWidth: 1 });
    assert.ok(Object.isFrozen(LABEL_DEFAULTS));
    const glyphs = new URL('../../apps/GeoAssets.Shared/wwwroot/glyphs/DejaVuSans-Regular/0-255.pbf', import.meta.url);
    assert.ok(readFileSync(glyphs).length > 0, 'the stack the layers ask for is committed');
});

test('glyphsUrlFor: the glyphs under the page\'s base, its {fontstack}/{range} placeholders not escaped', () => {
    assert.equal(glyphsUrlFor('https://app.example/'), 'https://app.example/_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf');
    assert.equal(glyphsUrlFor('https://app.example/geo/'), 'https://app.example/geo/_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf');
    assert.equal(glyphsUrlFor('https://app.example/geo/index.html?x=1#map'),
        'https://app.example/geo/_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf', 'a page\'s base is its folder');
    assert.equal(glyphsUrlFor('https://app.example/geo'), 'https://app.example/_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf',
        'without a trailing slash the last segment is a file, as the browser resolves it');
    assert.equal(glyphsUrlFor('https://0.0.0.1/'), 'https://0.0.0.1/_content/GeoAssets.Shared/glyphs/{fontstack}/{range}.pbf', 'MAUI\'s BlazorWebView origin');
    assert.ok(!glyphsUrlFor('https://app.example/').includes('%7B'));
    assert.throws(() => glyphsUrlFor('not a url'), TypeError);
});

test('labelFontSize: a positive fontSize, else the default 12', () => {
    assert.equal(labelFontSize({ fontSize: 14 }), 14);
    assert.equal(labelFontSize({ fontSize: 9.5 }), 9.5);
    assert.equal(labelFontSize({ fontSize: 0 }), 12);
    assert.equal(labelFontSize({ fontSize: -3 }), 12);
    assert.equal(labelFontSize({ fontSize: '14' }), 12, 'not a number');
    assert.equal(labelFontSize({ fontSize: NaN }), 12);
    assert.equal(labelFontSize({ fontSize: Infinity }), 12);
    assert.equal(labelFontSize({}), 12);
    assert.equal(labelFontSize(null), 12);
    assert.equal(labelFontSize(undefined), 12);
});

test('labelTextOffset: pixels in ems of the text size, a missing side 0; undefined for none or zeros', () => {
    assert.deepEqual(labelTextOffset({ offsetX: 6, offsetY: -3, fontSize: 12 }), [0.5, -0.25]);
    assert.deepEqual(labelTextOffset({ offsetY: 7, fontSize: 14 }), [0, 0.5]);
    assert.deepEqual(labelTextOffset({ offsetX: 6 }), [0.5, 0], 'the default size, 12');
    assert.deepEqual(labelTextOffset({ offsetX: 6, fontSize: 0 }), [0.5, 0], 'an unusable size is the default');
    assert.equal(labelTextOffset({ offsetX: 0, offsetY: 0, fontSize: 20 }), undefined);
    assert.equal(labelTextOffset({ offsetX: 0 }), undefined);
    assert.equal(labelTextOffset({ fontSize: 20 }), undefined);
    assert.equal(labelTextOffset({ offsetX: '6' }), undefined, 'not a number');
    assert.equal(labelTextOffset(null), undefined);
});

test('labelZoomRange: the type\'s layers\' zooms, raised to the label\'s minZoom − 1; null with no layer or no run', () => {
    assert.equal(labelZoomRange({}, null), null);
    assert.equal(labelZoomRange({}, []), null);
    assert.deepEqual(labelZoomRange({}, [{}]), [0, undefined], 'no minzoom is 0, no maxzoom no limit');
    assert.deepEqual(labelZoomRange({}, [{ minzoom: 3, maxzoom: 14 }, { minzoom: 5, maxzoom: 16 }]), [3, 16], 'the lowest min, the highest max');
    assert.deepEqual(labelZoomRange({}, [{ minzoom: 3, maxzoom: 14 }, { minzoom: 5 }]), [3, undefined], 'one without a max: no limit');
    assert.deepEqual(labelZoomRange({ minZoom: 10 }, [{ minzoom: 3, maxzoom: 16 }]), [9, 16], 'Leaflet 10 is MapLibre 9');
    assert.deepEqual(labelZoomRange({ minZoom: 2 }, [{ minzoom: 3, maxzoom: 16 }]), [3, 16], 'never below the type\'s layers');
    assert.deepEqual(labelZoomRange({ minZoom: 4 }, [{ minzoom: 3, maxzoom: 16 }]), [3, 16], 'MapLibre 3 = the layers\' own min');
    assert.deepEqual(labelZoomRange({ minZoom: 16 }, [{ minzoom: 3, maxzoom: 16 }]), [15, 16]);
    assert.equal(labelZoomRange({ minZoom: 17 }, [{ minzoom: 3, maxzoom: 16 }]), null, 'MapLibre 16 is the layers\' max: an empty run');
    assert.equal(labelZoomRange({ minZoom: 30 }, [{ minzoom: 3, maxzoom: 16 }]), null);
    assert.deepEqual(labelZoomRange({ minZoom: 30 }, [{ minzoom: 3 }]), [29, undefined], 'no max, no empty run');
    assert.equal(labelZoomRange({}, [{ minzoom: 16, maxzoom: 16 }]), null);
    assert.deepEqual(labelZoomRange({ minZoom: '10' }, [{ minzoom: 3, maxzoom: 16 }]), [3, 16], 'a minZoom that is not a number is none');
    assert.deepEqual(labelZoomRange(null, [{ minzoom: 3 }]), [3, undefined]);
});

test('labelLayerOf: a point label — its layer, filter, layout and paint, defaults filled in', () => {
    assert.deepEqual(labelLayerOf({ textField: 'name' }, 'a', 'point', [0, undefined], '', noScope), {
        id: 'a-label',
        type: 'symbol',
        source: 'geoassets',
        'source-layer': 'a',
        filter: labelFilter(POINT_GEOMETRY, 'name'),
        layout: {
            'symbol-placement': 'point',
            'text-field': ['to-string', ['get', 'name']],
            'text-font': ['DejaVuSans-Regular'],
            'text-size': 12,
            'text-allow-overlap': false
        },
        paint: { 'text-color': '#000000', 'text-halo-color': '#ffffff', 'text-halo-width': 1 }
    });
});

test('labelLayerOf: a styled point label — size, offset in ems, a fixed rotation, colors, no halo, zooms', () => {
    const label = { textField: 'code', fontSize: 10, offsetX: 5, offsetY: -10, rotationAngle: 30, textColor: '#123456', haloColor: '#fedcba', haloWidth: 0 };
    const layer = labelLayerOf(label, 'a', 'point', [9, 16], '', noScope);
    assert.equal(layer.layout['text-size'], 10);
    assert.deepEqual(layer.layout['text-offset'], [0.5, -1]);
    assert.equal(layer.layout['text-rotate'], 30);
    assert.deepEqual(layer.paint, { 'text-color': '#123456', 'text-halo-color': '#fedcba', 'text-halo-width': 0 });
    assert.equal(layer.minzoom, 9);
    assert.equal(layer.maxzoom, 16);
});

test('labelLayerOf: a rotation field reads the feature\'s attribute, the angle as its fallback', () => {
    const layer = labelLayerOf({ textField: 'n', rotationField: 'bearing', rotationAngle: 15 }, 'a', 'point', [0, undefined], '', noScope);
    assert.deepEqual(layer.layout['text-rotate'], ['case', ['has', 'bearing'], ['to-number', ['get', 'bearing'], 15], 15]);
    const noAngle = labelLayerOf({ textField: 'n', rotationField: 'bearing' }, 'a', 'point', [0, undefined], '', noScope);
    assert.deepEqual(noAngle.layout['text-rotate'], ['case', ['has', 'bearing'], ['to-number', ['get', 'bearing'], 0], 0]);
    const none = labelLayerOf({ textField: 'n', rotationField: '  ' }, 'a', 'point', [0, undefined], '', noScope);
    assert.equal('text-rotate' in none.layout, false, 'a blank field and no angle rotate nothing');
});

test('labelLayerOf: a line label is placed along the line\'s middle and never rotated', () => {
    const layer = labelLayerOf({ textField: 'name', rotationAngle: 30, rotationField: 'bearing', offsetY: 6 }, 'c', 'line', [2, 18], '', noScope);
    assert.equal(layer.id, 'c-label-line');
    assert.equal(layer.layout['symbol-placement'], 'line-center');
    assert.deepEqual(layer.filter, labelFilter(LINE_GEOMETRY, 'name'));
    assert.equal('text-rotate' in layer.layout, false);
    assert.deepEqual(layer.layout['text-offset'], [0, 0.5], 'the offset still applies');
    assert.equal(layer.minzoom, 2);
    assert.equal(layer.maxzoom, 18);
});

test('labelLayerOf: a silo\'s label is scoped to its tile set', () => {
    const layer = labelLayerOf({ textField: 'name' }, 'a', 'point', [0, undefined], 'coelba.local', noScope);
    assert.equal(layer.id, 'geoassets-silo:coelba.local/a-label');
    assert.equal(layer.source, 'geoassets-silo:coelba.local/geoassets');
    assert.equal(layer['source-layer'], 'a', 'the tiles\' own layer name');
});

test('labelLayerOf: the hidden rules and classes of the type\'s scope hide their labels too', () => {
    const typeScope = { layer: null, rules: [{ conditions: [eq('k', 'v')], visible: false }], scheme: null };
    const layer = labelLayerOf({ textField: 'name' }, 'a', 'point', [0, undefined], '', typeScope);
    assert.deepEqual(layer.filter, ['all', labelFilter(POINT_GEOMETRY, 'name'), ['!', ['==', get('k'), 'v']]]);
});

test('labelLayerOf: unusable colors and halo widths fall back to the defaults', () => {
    const layer = labelLayerOf({ textField: 'n', textColor: ' ', haloColor: '', haloWidth: -1 }, 'a', 'point', [0, undefined], '', noScope);
    assert.deepEqual(layer.paint, { 'text-color': '#000000', 'text-halo-color': '#ffffff', 'text-halo-width': 1 });
    assert.equal(labelLayerOf({ textField: 'n', haloWidth: '2' }, 'a', 'point', [0, undefined], '', noScope).paint['text-halo-width'], 1);
});

test('labelLayerOf: null without a text field, a source-layer, a known kind or a zoom range', () => {
    assert.equal(labelLayerOf({ textField: '' }, 'a', 'point', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf({ textField: '   ' }, 'a', 'point', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf({}, 'a', 'point', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf(null, 'a', 'point', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf({ textField: 'n' }, '', 'point', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf({ textField: 'n' }, 'a', 'polygon', [0, undefined], '', noScope), null);
    assert.equal(labelLayerOf({ textField: 'n' }, 'a', 'point', null, '', noScope), null);
    assert.deepEqual(labelLayerOf({ textField: 'n' }, 'a', 'point', [0, undefined], '', null).filter, labelFilter(POINT_GEOMETRY, 'n'),
        'no type scope adds no filter');
});

const labelTileLayers = () => [
    ...kernelTileLayers(),
    tileLayer('c-line', 'c', 'line', 'geoassets'),
    tileLayer('d-point', 'd', 'circle', 'geoassets', { minzoom: 12, maxzoom: 20 }),
    tileLayer('d-line', 'd', 'line', 'geoassets', { minzoom: 10, maxzoom: 18 }),
    tileLayer('e-aggregate', 'e', 'circle', 'geoassets')
];

test('labelLayersOf: nothing without a scope or labels', () => {
    assert.deepEqual(labelLayersOf(null, labelTileLayers(), ''), []);
    assert.deepEqual(labelLayersOf({}, labelTileLayers(), ''), []);
    assert.deepEqual(labelLayersOf({ labels: [] }, labelTileLayers(), ''), []);
    assert.deepEqual(labelLayersOf({ labels: [{ assetTypeId: 'a', textField: 'name' }] }, null, ''), []);
});

test('labelLayersOf: a point layer over -point/-fill, a line layer over -line, each at its own layers\' zooms', () => {
    const scope = { labels: [
        { assetTypeId: 'A', textField: 'name' },
        { assetTypeId: 'c', textField: 'code' },
        { assetTypeId: 'd', textField: 'name', minZoom: 15 }
    ] };
    const layers = labelLayersOf(scope, labelTileLayers(), '');
    assert.deepEqual(layers.map(l => l.id), ['a-label', 'c-label-line', 'd-label', 'd-label-line']);
    assert.deepEqual(layers.map(l => l['source-layer']), ['a', 'c', 'd', 'd']);
    assert.deepEqual(layers.map(l => [l.minzoom, l.maxzoom]), [[undefined, undefined], [undefined, undefined], [14, 20], [14, 18]]);
    assert.deepEqual(layers[1].layout['text-field'], ['to-string', ['get', 'code']]);
});

test('labelLayersOf: disabled and blank labels are skipped, an unset enabled draws, the first label of a type wins', () => {
    const scope = { labels: [
        { assetTypeId: 'a', enabled: false, textField: 'skipped' },
        { assetTypeId: 'a', enabled: true, textField: '  ' },
        { assetTypeId: 'a', textField: 'first' },
        { assetTypeId: 'A', enabled: true, textField: 'second' },
        null
    ] };
    const layers = labelLayersOf(scope, labelTileLayers(), '');
    assert.equal(layers.length, 1);
    assert.deepEqual(layers[0].layout['text-field'], ['to-string', ['get', 'first']]);
});

test('labelLayersOf: no label for a type without feature layers — an aggregate alone or another source\'s layer', () => {
    const scope = { labels: [{ assetTypeId: 'e', textField: 'n' }, { assetTypeId: 'zzz', textField: 'n' }] };
    assert.deepEqual(labelLayersOf(scope, labelTileLayers(), ''), []);
    const otherSource = [tileLayer('f-point', 'f', 'circle', 'geoassets-features')];
    assert.deepEqual(labelLayersOf({ labels: [{ assetTypeId: 'f', textField: 'n' }] }, otherSource, ''), []);
});

test('labelLayersOf: the tiles\' own source-layer name is kept, matched ignoring case', () => {
    const layers = labelLayersOf({ labels: [{ assetTypeId: 'abc', textField: 'n' }] },
        [tileLayer('ABC-point', 'ABC', 'circle', 'geoassets')], '');
    assert.deepEqual(layers.map(l => [l.id, l['source-layer']]), [['ABC-label', 'ABC']]);
});

test('labelLayersOf: a label\'s minZoom past its layers\' zooms draws nothing', () => {
    const scope = { labels: [{ assetTypeId: 'd', textField: 'n', minZoom: 20 }] };
    assert.deepEqual(labelLayersOf(scope, labelTileLayers(), '').map(l => l.id), ['d-label'], 'd-line stops at 18, d-point at 20');
    assert.deepEqual(labelLayersOf({ labels: [{ assetTypeId: 'd', textField: 'n', minZoom: 22 }] }, labelTileLayers(), ''), []);
});

test('labelLayersOf: the type\'s hidden rules and classes filter its labels', () => {
    const scope = {
        rules: [{ assetTypeId: 'a', conditions: [eq('k', 'v')], visible: false }],
        classifications: [{ assetTypeId: 'c', fieldName: 'f', method: 'uniqueValues', classes: [{ value: 'p', visible: false }] }],
        labels: [{ assetTypeId: 'a', textField: 'n' }, { assetTypeId: 'c', textField: 'n' }, { assetTypeId: 'b', textField: 'n' }]
    };
    const layers = labelLayersOf(scope, labelTileLayers(), '');
    assert.deepEqual(layers.map(l => l.id), ['a-label', 'c-label-line', 'b-label']);
    assert.deepEqual(layers[0].filter, ['all', labelFilter(POINT_GEOMETRY, 'n'), ['!', ['==', get('k'), 'v']]]);
    assert.equal(layers[1].filter[0], 'all');
    assert.deepEqual(layers[1].filter[1], labelFilter(LINE_GEOMETRY, 'n'));
    assert.equal(layers[1].filter.length, 3, 'the hidden class\'s filter');
    assert.deepEqual(layers[2].filter, labelFilter(POINT_GEOMETRY, 'n'), 'another type\'s hidden rule doesn\'t touch b');
});

test('labelLayersOf: tenant isolation — a set labels only its own source\'s layers, under its own ids', () => {
    const scope = { labels: [{ assetTypeId: 'a', textField: 'n' }, { assetTypeId: 'b', textField: 'n' }] };
    const layers = [...kernelTileLayers(), ...siloTileLayers()];
    const silo = labelLayersOf(scope, layers, 'coelba.local');
    assert.deepEqual(silo.map(l => l.id), ['geoassets-silo:coelba.local/a-label', 'geoassets-silo:coelba.local/b-label']);
    assert.ok(silo.every(l => l.source === siloSource));
    const kernel = labelLayersOf(scope, layers, '');
    assert.deepEqual(kernel.map(l => l.id), ['a-label', 'b-label']);
    assert.ok(kernel.every(l => l.source === 'geoassets'));
    assert.deepEqual(labelLayersOf(scope, siloTileLayers(), ''), [], 'the kernel\'s set over a silo\'s layers alone labels nothing');
});

test('compileTileSetScope: labels are labelLayersOf the set\'s scope; none without a scope', () => {
    assert.deepEqual(compileTileSetScope(null, kernelTileLayers(), '').labels, []);
    assert.deepEqual(compileTileSetScope({ layers: [], rules: [], classifications: [] }, kernelTileLayers(), '').labels, []);
    const scope = { tenantDomain: '', layers: [{ layerId: 'b', visible: false }], rules: [], classifications: [],
        labels: [{ assetTypeId: 'a', enabled: true, textField: 'name', fontSize: 14 }] };
    const plan = compileTileSetScope(scope, labelTileLayers(), '');
    assert.deepEqual(plan.labels, labelLayersOf(scope, labelTileLayers(), ''));
    assert.deepEqual(plan.labels.map(l => l.id), ['a-label']);
    assert.equal(plan.labels[0].layout['text-size'], 14);
    assert.equal(plan.layers.has('a-label'), false, 'the labels are not tile layers the scope restyles');
});

test('compileTileSetScope: each tile set draws only its own tenant\'s labels', () => {
    const payload = { tileSets: [
        { tenantDomain: 'COELBA.local', layers: [], rules: [], classifications: [], labels: [{ assetTypeId: 'b', enabled: true, textField: 'silo' }] },
        { tenantDomain: '', layers: [], rules: [], classifications: [], labels: [{ assetTypeId: 'a', enabled: true, textField: 'kernel' }] }
    ] };
    const layers = [...kernelTileLayers(), ...siloTileLayers()];
    const kernel = compileTileSetScope(tileSetScopeOf(payload, ''), layers, '');
    assert.deepEqual(kernel.labels.map(l => [l.id, l.layout['text-field']]), [['a-label', ['to-string', ['get', 'kernel']]]]);
    const silo = compileTileSetScope(tileSetScopeOf(payload, 'coelba.local'), layers, 'coelba.local');
    assert.deepEqual(silo.labels.map(l => [l.id, l.layout['text-field']]),
        [['geoassets-silo:coelba.local/b-label', ['to-string', ['get', 'silo']]]]);
    const other = compileTileSetScope(tileSetScopeOf(payload, 'cemig.local'), layers, 'cemig.local');
    assert.deepEqual(other.labels, []);
});

test('tileSetKeyOfHit: a tile hit names its tile set, a provider-drawn feature none (XD01-522)', () => {
    assert.equal(tileSetKeyOfHit({ source: 'geoassets' }), '');
    assert.equal(tileSetKeyOfHit({ source: 'geoassets-raster' }), '');
    assert.equal(tileSetKeyOfHit({ source: 'geoassets-silo:coelba.local/geoassets' }), 'coelba.local');
    assert.equal(tileSetKeyOfHit({ source: 'geoassets-silo:cemar.local/geoassets-source-mvt-basemap' }), 'cemar.local');
    assert.equal(tileSetKeyOfHit({ source: 'geoassets-features' }), null);
    assert.equal(tileSetKeyOfHit({}), null);
    assert.equal(tileSetKeyOfHit(undefined), null);
});
