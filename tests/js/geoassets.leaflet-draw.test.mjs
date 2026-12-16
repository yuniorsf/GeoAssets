// XD01-692 / XD01-693 — what geoassets.js asks of Leaflet-Geoman in the Leaflet render modes, against a Geoman double
// shaped like 2.18.3's internals: a feature draw is armed for one feature (its marker draw would otherwise go on placing
// points), and the tool bar's shortcuts read a box selection as begun only once its first corner is placed (Geoman adds
// the rectangle's start marker, hidden, as soon as the draw is armed). geoassets.js is evaluated in a node:vm context
// with just enough of Leaflet and the DOM to create a map (as geoassets.map-tool-shortcuts.test.mjs does to load).
// Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.leaflet-draw.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const SOURCE = readFileSync(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url), 'utf8');

/** A Geoman draw handler double: `_startMarker._icon` carries the classes Geoman toggles on it. */
function rectangleDraw({ started }) {
    const classes = new Set(['marker-icon', 'rect-start-marker']);
    if (started) classes.add('visible');
    const startMarker = { _icon: { classList: { contains: c => classes.has(c) } } };
    // As in Geoman 2.18.3: the start marker is in the draw's layer group from the moment the draw is enabled.
    return { _startMarker: startMarker, _layerGroup: { hasLayer: layer => layer === startMarker } };
}

/** geoassets.js with one Leaflet map ('geoassets-map') whose Geoman double records enableDraw and reports `activeShape`. */
function load({ activeShape = null, draws = {} } = {}) {
    const listeners = [];
    const enableDrawCalls = [];
    const pm = {
        Draw: { getActiveShape: () => activeShape, ...draws },
        globalDrawModeEnabled: () => activeShape !== null,
        enableDraw: (shape, options) => { enableDrawCalls.push({ shape, options }); },
        disableDraw() { },
        setGlobalOptions() { },
        getGlobalOptions: () => ({ snappable: true, snapDistance: 15 })
    };
    const map = { pm, on() { }, setView() { return map; } };
    const L = {
        map: () => map,
        tileLayer: () => ({ addTo() { return this; } }),
        canvas: () => ({}),
        TileLayer: { extend: () => function () { }, WMS: { prototype: { initialize() { } }, extend: () => function () { } } },
        DomEvent: { on() { } },
        Util: { bind: (fn, obj, ...args) => fn.bind(obj, ...args), emptyImageUrl: '' }
    };
    const document = {
        baseURI: 'http://localhost/',
        addEventListener(type, handler, capture) { listeners.push({ type, handler, capture }); },
        removeEventListener() { },
        createElement() { return { setAttribute() { } }; }
    };
    const window = {};
    const context = { window, L, document, console, URL, setTimeout, clearTimeout };
    vm.createContext(context);
    vm.runInContext(SOURCE, context);
    const api = context.window.GeoAssets ?? context.GeoAssets;
    api.initializeMap('geoassets-map', -15.79, -47.88, 17, 'leaflet');

    const calls = [];
    api.mapToolShortcuts.attach({ invokeMethodAsync(method, ...args) { calls.push([method, ...args]); return Promise.resolve(); } }, 'geoassets-map');
    const escape = () => {
        const event = { key: 'Escape', target: { isContentEditable: false, closest: () => null }, preventDefault() { } };
        for (const l of listeners.filter(l => l.type === 'keydown')) l.handler(event);
        return calls.at(-1);
    };
    return { api, enableDrawCalls, escape };
}

test('a feature draw is armed for one feature: Geoman does not go on drawing after it', () => {
    const { api, enableDrawCalls } = load();
    for (const geometry of ['Point', 'LineString', 'Polygon']) api.enableDraw('geoassets-map', geometry);

    assert.deepEqual(enableDrawCalls.map(c => c.shape), ['Marker', 'Line', 'Polygon']);
    for (const call of enableDrawCalls) assert.equal(call.options?.continueDrawing, false, `${call.shape} is armed without continueDrawing`);
});

test('a box armed with no corner placed is not a gesture in progress, though its hidden start marker is in its layer group', () => {
    const { escape } = load({ activeShape: 'Rectangle', draws: { Rectangle: rectangleDraw({ started: false }) } });
    assert.deepEqual(escape(), ['OnMapToolShortcutFromJs', 'escape', false]);
});

test('a box whose first corner is placed (its start marker shown) is a gesture in progress', () => {
    const { escape } = load({ activeShape: 'Rectangle', draws: { Rectangle: rectangleDraw({ started: true }) } });
    assert.deepEqual(escape(), ['OnMapToolShortcutFromJs', 'escape', true]);
});

test('a fence or a line is in progress once it has a vertex, not before', () => {
    const drawWith = latLngs => ({ _layer: { getLatLngs: () => latLngs } });
    for (const shape of ['Polygon', 'Line']) {
        assert.deepEqual(load({ activeShape: shape, draws: { [shape]: drawWith([]) } }).escape(), ['OnMapToolShortcutFromJs', 'escape', false], `${shape} armed`);
        assert.deepEqual(load({ activeShape: shape, draws: { [shape]: drawWith([{ lat: 0, lng: 0 }]) } }).escape(), ['OnMapToolShortcutFromJs', 'escape', true], `${shape} begun`);
    }
});
