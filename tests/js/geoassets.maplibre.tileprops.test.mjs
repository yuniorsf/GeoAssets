// Tile properties (XD01-512): the pure helpers of geoassets.maplibre.js that put a tile set's ?props= in its vector
// source's tile URLs. Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.maplibre.tileprops.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import {
    TILE_PROPS_PARAM, TILE_PROPS_MAX, TILE_RESERVED_PROPS, isTilePropKey, canonicalTileProps, sameTileProps, withTileProps,
    isTileVectorSource, sourceTileUrls, tileSetPropsOf, planStyleUpdate, isUnder, tokenSetFor, scopedTileId, scopeTileStyle,
    tokenScopeOf, TILE_VECTOR_SOURCE, TILE_RASTER_SOURCE, TILE_KEYED_SOURCE_PREFIX
} from '../../apps/GeoAssets.Shared/wwwroot/js/geoassets.maplibre.js';

const MVT = 'https://gw/tiles/assets/a-1-0.1/{z}/{x}/{y}.mvt';
const PNG = 'https://gw/tiles/assets/a-1-0.1/{z}/{x}/{y}.png';

const style = (v, { raster = false, keyed = false } = {}) => ({
    version: 8,
    metadata: { 'geoassets:version': v },
    sources: Object.assign(
        { geoassets: { type: 'vector', tiles: [`https://gw/tiles/assets/${v}/{z}/{x}/{y}.mvt`], maxzoom: 18, promoteId: 'id' } },
        raster ? { 'geoassets-raster': { type: 'raster', tiles: [`https://gw/tiles/assets/${v}/{z}/{x}/{y}.png`], tileSize: 256 } } : {},
        keyed ? { 'geoassets-source-mvt-basemap': { type: 'vector', tiles: ['https://gw/tiles/sources/basemap/b1/{z}/{x}/{y}.mvt'] } } : {}),
    layers: [{ id: 't-point', type: 'circle', source: 'geoassets', 'source-layer': 't' }]
});

// ── Constants ────────────────────────────────────────────────────────────────────────────────────────────────────

test('the constants match the kernel (C# TileRequestedProperties)', () => {
    assert.equal(TILE_PROPS_PARAM, 'props');
    assert.equal(TILE_PROPS_MAX, 8);
    assert.deepEqual([...TILE_RESERVED_PROPS], ['id', 'name', 'assetTypeId', 'layerId']);
    assert.ok(Object.isFrozen(TILE_RESERVED_PROPS));
});

// ── isTilePropKey ────────────────────────────────────────────────────────────────────────────────────────────────

test('isTilePropKey takes 1 to 64 of A-Z a-z 0-9 _ . : -', () => {
    for (const key of ['NU_ALTURA', 'a', 'ns:key', 'a.b', 'with-dash', '_', '0', 'id', 'k'.repeat(64)])
        assert.ok(isTilePropKey(key), key);
    for (const key of ['', ' ', ' a', 'a b', 'a,b', 'a/b', 'a?b', 'a&b', 'a=b', 'a%2C', 'ação', 'k'.repeat(65), null, undefined, 42, {}])
        assert.ok(!isTilePropKey(key), String(key));
});

// ── canonicalTileProps ───────────────────────────────────────────────────────────────────────────────────────────

test('canonicalTileProps trims, drops invalid and reserved keys, de-duplicates and sorts ordinally', () => {
    assert.deepEqual(
        canonicalTileProps(['b', ' a ', 'B', 'a', null, '', '  ', 'id', 'x y', 'name', '_z', 'Z', 42]),
        { props: ['B', 'Z', '_z', 'a', 'b'], overLimit: [] });
});

test('canonicalTileProps is the same for the same set in any order', () => {
    assert.deepEqual(canonicalTileProps(['TIPO', 'NU_ALTURA', 'TIPO']), canonicalTileProps(['NU_ALTURA', 'TIPO']));
});

test('canonicalTileProps keeps the first TILE_PROPS_MAX, the rest over the limit', () => {
    const keys = Array.from({ length: 10 }, (_, i) => `k${i}`).reverse();
    const { props, overLimit } = canonicalTileProps(keys);
    assert.deepEqual(props, ['k0', 'k1', 'k2', 'k3', 'k4', 'k5', 'k6', 'k7']);
    assert.deepEqual(overLimit, ['k8', 'k9']);
});

test('canonicalTileProps takes another cap; a negative one is none, a non-integer the default', () => {
    assert.deepEqual(canonicalTileProps(['c', 'b', 'a'], 2), { props: ['a', 'b'], overLimit: ['c'] });
    assert.deepEqual(canonicalTileProps(['c', 'b', 'a'], 0), { props: [], overLimit: ['a', 'b', 'c'] });
    assert.deepEqual(canonicalTileProps(['c', 'b', 'a'], -3), { props: [], overLimit: ['a', 'b', 'c'] });
    const ten = Array.from({ length: 10 }, (_, i) => `k${i}`);
    assert.equal(canonicalTileProps(ten, 2.5).props.length, TILE_PROPS_MAX);
    assert.equal(canonicalTileProps(ten, 'x').props.length, TILE_PROPS_MAX);
});

test('canonicalTileProps of anything but an array is none', () => {
    for (const value of [null, undefined, 'a,b', 42, {}])
        assert.deepEqual(canonicalTileProps(value), { props: [], overLimit: [] });
});

// ── sameTileProps ────────────────────────────────────────────────────────────────────────────────────────────────

test('sameTileProps compares canonical lists element by element', () => {
    assert.ok(sameTileProps(['a', 'b'], ['a', 'b']));
    assert.ok(sameTileProps([], []));
    assert.ok(sameTileProps(null, []));
    assert.ok(sameTileProps(undefined, null));
    assert.ok(!sameTileProps(['a', 'b'], ['b', 'a']));
    assert.ok(!sameTileProps(['a'], ['a', 'b']));
    assert.ok(!sameTileProps(['a'], []));
    assert.ok(!sameTileProps(['A'], ['a']));
});

// ── withTileProps ────────────────────────────────────────────────────────────────────────────────────────────────

test('withTileProps adds ?props= with the canonical list, {z}/{x}/{y} unencoded', () => {
    assert.equal(withTileProps(MVT, ['TIPO', 'NU_ALTURA', 'id', 'TIPO']), MVT + '?props=NU_ALTURA,TIPO');
});

test('withTileProps replaces a props it has, keeping its other parameters in place', () => {
    assert.equal(withTileProps(MVT + '?a=1&props=OLD&b=2', ['NEW']), MVT + '?a=1&b=2&props=NEW');
    assert.equal(withTileProps(MVT + '?props=OLD&props=OLDER', ['NEW']), MVT + '?props=NEW');
    assert.equal(withTileProps(MVT + '?props', ['NEW']), MVT + '?props=NEW');
});

test('withTileProps keeps a parameter merely starting with props', () => {
    assert.equal(withTileProps(MVT + '?propsX=1', ['a']), MVT + '?propsX=1&props=a');
});

test('withTileProps without props removes the parameter, giving the URL as the style wrote it', () => {
    assert.equal(withTileProps(MVT + '?props=A,B', []), MVT);
    assert.equal(withTileProps(MVT + '?a=1&props=A', null), MVT + '?a=1');
    assert.equal(withTileProps(MVT, []), MVT);
    assert.equal(withTileProps(MVT, ['id', 'name', 'bad key']), MVT, 'nothing valid to ask for');
});

test('withTileProps keeps the fragment after the query', () => {
    assert.equal(withTileProps(MVT + '#frag', ['a']), MVT + '?props=a#frag');
    assert.equal(withTileProps(MVT + '?x=1&props=b#frag', ['a']), MVT + '?x=1&props=a#frag');
    assert.equal(withTileProps(MVT + '?props=b#frag', []), MVT + '#frag');
});

test('withTileProps caps the list like the kernel', () => {
    const url = withTileProps(MVT, Array.from({ length: 12 }, (_, i) => `k${String(i).padStart(2, '0')}`));
    assert.equal(url, MVT + '?props=k00,k01,k02,k03,k04,k05,k06,k07');
});

test('withTileProps returns anything but a string as is', () => {
    assert.equal(withTileProps(null, ['a']), null);
    assert.equal(withTileProps(undefined, ['a']), undefined);
});

test('withTileProps twice is the same as once', () => {
    const once = withTileProps(MVT, ['b', 'a']);
    assert.equal(withTileProps(once, ['a', 'b']), once);
});

// ── isTileVectorSource / sourceTileUrls ──────────────────────────────────────────────────────────────────────────

test('isTileVectorSource is the kernel\'s and each silo\'s vector source only', () => {
    assert.ok(isTileVectorSource(TILE_VECTOR_SOURCE));
    assert.ok(isTileVectorSource(scopedTileId('coelba.local', TILE_VECTOR_SOURCE)));
    assert.ok(!isTileVectorSource(TILE_RASTER_SOURCE));
    assert.ok(!isTileVectorSource(scopedTileId('coelba.local', TILE_RASTER_SOURCE)));
    assert.ok(!isTileVectorSource(TILE_KEYED_SOURCE_PREFIX + 'mvt-basemap'));
    assert.ok(!isTileVectorSource('geoassets-features'));
    assert.ok(!isTileVectorSource(undefined));
});

test('sourceTileUrls adds props to the vector source\'s URLs only, as copies', () => {
    const tiles = [MVT, MVT.replace('gw', 'gw2')];
    const vector = sourceTileUrls(TILE_VECTOR_SOURCE, tiles, ['NU_ALTURA']);
    assert.deepEqual(vector, [MVT + '?props=NU_ALTURA', MVT.replace('gw', 'gw2') + '?props=NU_ALTURA']);
    assert.deepEqual(tiles, [MVT, MVT.replace('gw', 'gw2')], 'the style\'s own URLs are untouched');

    const raster = sourceTileUrls(TILE_RASTER_SOURCE, [PNG], ['NU_ALTURA']);
    assert.deepEqual(raster, [PNG]);
    assert.deepEqual(sourceTileUrls(TILE_KEYED_SOURCE_PREFIX + 'mvt-basemap', ['https://gw/tiles/sources/b/1/{z}/{x}/{y}.mvt'], ['a']),
        ['https://gw/tiles/sources/b/1/{z}/{x}/{y}.mvt']);
    assert.deepEqual(sourceTileUrls(scopedTileId('coelba.local', TILE_VECTOR_SOURCE), [MVT], ['a']), [MVT + '?props=a']);
});

test('sourceTileUrls of no tiles is none', () => {
    assert.deepEqual(sourceTileUrls(TILE_VECTOR_SOURCE, undefined, ['a']), []);
    assert.deepEqual(sourceTileUrls(TILE_VECTOR_SOURCE, null, ['a']), []);
});

test('sourceTileUrls without props is the style\'s URLs', () => {
    assert.deepEqual(sourceTileUrls(TILE_VECTOR_SOURCE, [MVT], []), [MVT]);
    assert.deepEqual(sourceTileUrls(TILE_VECTOR_SOURCE, [MVT], undefined), [MVT]);
});

// ── tileSetPropsOf ───────────────────────────────────────────────────────────────────────────────────────────────

test('tileSetPropsOf reads the tile set\'s own properties, canonical and capped', () => {
    const payload = {
        tileSets: [
            { tenantDomain: '', properties: ['TENSAO', 'NU_ALTURA'] },
            { tenantDomain: 'COELBA.local', properties: ['NU_ALTURA', 'id', 'NU_ALTURA'] },
            { tenantDomain: 'cemar.local', properties: Array.from({ length: 10 }, (_, i) => `k${i}`) },
            { tenantDomain: 'cemig.local' }
        ]
    };
    assert.deepEqual(tileSetPropsOf(payload, ''), ['NU_ALTURA', 'TENSAO']);
    assert.deepEqual(tileSetPropsOf(payload, 'coelba.local'), ['NU_ALTURA']);
    assert.equal(tileSetPropsOf(payload, 'cemar.local').length, TILE_PROPS_MAX);
    assert.deepEqual(tileSetPropsOf(payload, 'cemig.local'), []);
    assert.deepEqual(tileSetPropsOf(payload, 'other.local'), []);
});

test('tileSetPropsOf of no payload is none', () => {
    assert.deepEqual(tileSetPropsOf(null, ''), []);
    assert.deepEqual(tileSetPropsOf({}, ''), []);
    assert.deepEqual(tileSetPropsOf({ tileSets: null }, 'coelba.local'), []);
});

// ── planStyleUpdate keeps props across a {v} swap ────────────────────────────────────────────────────────────────

test('without props, planStyleUpdate re-points the style\'s URLs as before', () => {
    const plan = planStyleUpdate(style('a-1-0.1'), style('a-1-0.2'));
    assert.deepEqual(plan, { kind: 'tiles', tiles: [{ sourceId: 'geoassets', tiles: ['https://gw/tiles/assets/a-1-0.2/{z}/{x}/{y}.mvt'] }] });
    assert.deepEqual(planStyleUpdate(style('a-1-0.1'), style('a-1-0.2'), []), plan);
});

test('a {v} swap keeps the props on the vector source only', () => {
    const plan = planStyleUpdate(style('a-1-0.1', { raster: true }), style('a-1-0.2', { raster: true }), ['NU_ALTURA', 'TIPO']);
    assert.equal(plan.kind, 'tiles');
    assert.deepEqual(plan.tiles, [
        { sourceId: 'geoassets', tiles: ['https://gw/tiles/assets/a-1-0.2/{z}/{x}/{y}.mvt?props=NU_ALTURA,TIPO'] },
        { sourceId: 'geoassets-raster', tiles: ['https://gw/tiles/assets/a-1-0.2/{z}/{x}/{y}.png'] }
    ]);
});

test('a {v} swap of a silo\'s style keeps its props on its scoped vector source', () => {
    const key = 'coelba.local';
    const plan = planStyleUpdate(scopeTileStyle(style('s-1-0.1', { raster: true }), key), scopeTileStyle(style('s-1-0.2', { raster: true }), key), ['NU_ALTURA']);
    const vector = plan.tiles.find(t => t.sourceId === scopedTileId(key, 'geoassets'));
    const raster = plan.tiles.find(t => t.sourceId === scopedTileId(key, 'geoassets-raster'));
    assert.deepEqual(vector.tiles, ['https://gw/tiles/assets/s-1-0.2/{z}/{x}/{y}.mvt?props=NU_ALTURA']);
    assert.deepEqual(raster.tiles, ['https://gw/tiles/assets/s-1-0.2/{z}/{x}/{y}.png']);
});

test('props never reach a keyed source on a {v} swap', () => {
    const current = style('a-1-0.1', { keyed: true });
    const next = style('a-1-0.2', { keyed: true });
    next.sources['geoassets-source-mvt-basemap'].tiles = ['https://gw/tiles/sources/basemap/b2/{z}/{x}/{y}.mvt'];
    const plan = planStyleUpdate(current, next, ['NU_ALTURA']);
    assert.deepEqual(plan.tiles.find(t => t.sourceId === 'geoassets-source-mvt-basemap').tiles, ['https://gw/tiles/sources/basemap/b2/{z}/{x}/{y}.mvt']);
});

test('the same {v} is no change whatever the props; a new style is still a rebuild', () => {
    assert.deepEqual(planStyleUpdate(style('a-1-0.1'), style('a-1-0.1'), ['NU_ALTURA']), { kind: 'none', tiles: [] });
    assert.deepEqual(planStyleUpdate(null, style('a-1-0.1'), ['NU_ALTURA']), { kind: 'rebuild', tiles: [] });
    const relayered = style('a-1-0.2');
    relayered.layers = [{ id: 'other', type: 'line', source: 'geoassets', 'source-layer': 'o' }];
    assert.equal(planStyleUpdate(style('a-1-0.1'), relayered, ['NU_ALTURA']).kind, 'rebuild');
});

// ── Token scopes are unaffected by the query string ──────────────────────────────────────────────────────────────

test('a tile URL with ?props= is still under its tile set\'s token scope, and the most specific set still wins', () => {
    const kernel = { key: '', tokenScope: tokenScopeOf('https://gw/tiles/style.json') };
    const coelba = { key: 'coelba.local', tokenScope: 'https://gw/silos/coelba.local/tiles/' };
    const kernelTile = withTileProps('https://gw/tiles/assets/v/{z}/{x}/{y}.mvt', ['NU_ALTURA']).replace('{z}/{x}/{y}', '14/1/2');
    const siloTile = withTileProps('https://gw/silos/coelba.local/tiles/assets/v/{z}/{x}/{y}.mvt', ['NU_ALTURA']).replace('{z}/{x}/{y}', '14/1/2');

    assert.ok(isUnder(kernelTile, kernel.tokenScope));
    assert.ok(isUnder(siloTile, coelba.tokenScope));
    assert.ok(!isUnder(kernelTile, coelba.tokenScope));
    assert.equal(tokenSetFor([kernel, coelba], kernelTile), kernel);
    assert.equal(tokenSetFor([kernel, coelba], siloTile), coelba);
    assert.equal(tokenSetFor([kernel, coelba], 'https://evil/tiles/assets/v/14/1/2.mvt?props=NU_ALTURA'), null);
});

test('a props value naming another path never moves a URL under another scope', () => {
    const coelba = { key: 'coelba.local', tokenScope: 'https://gw/silos/coelba.local/tiles/' };
    assert.ok(!isUnder('https://gw/tiles/assets/v/14/1/2.mvt?props=/silos/coelba.local/tiles/', coelba.tokenScope));
});
