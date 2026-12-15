// XD01-687 — the map tool bar's single-key shortcuts (N Navigate, S Select, D Draw, Esc back to Navigate) in geoassets.js:
// GeoAssets.mapToolShortcuts.shortcutOf, the pure filter of a keydown (chords, text fields, the properties form, dialogs
// and the bar's own menus are left alone), and attach/detach, the one document keydown listener per map div that calls
// the bar's OnMapToolShortcutFromJs. geoassets.js is evaluated in a node:vm context with just enough of Leaflet and the
// DOM to load (as geoassets.wms-tiles.test.mjs does).
// Node's own test runner, no npm dependency:
//   node --test tests/js/geoassets.map-tool-shortcuts.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const SOURCE = readFileSync(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url), 'utf8');

/** geoassets.js loaded with a document that records its listeners (and, given `elements`, finds the map divs); `fire` dispatches a keydown to them. */
function load(elements = null) {
    const listeners = [];
    const L = {
        TileLayer: { extend: () => function () { }, WMS: { prototype: { initialize() { } }, extend: () => function () { } } },
        DomEvent: { on() { } },
        Util: { bind: (fn, obj, ...args) => fn.bind(obj, ...args), emptyImageUrl: '' }
    };
    const document = {
        addEventListener(type, handler, capture) { listeners.push({ type, handler, capture }); },
        removeEventListener(type, handler, capture) {
            const i = listeners.findIndex(l => l.type === type && l.handler === handler && l.capture === capture);
            if (i >= 0) listeners.splice(i, 1);
        },
        createElement() { return { setAttribute() { } }; }
    };
    // With `elements` (div id → its client rects), the document finds the map div; without, it has no getElementById.
    if (elements) document.getElementById = id => (id in elements ? { getClientRects: () => elements[id] } : null);
    const window = {};
    const context = { window, L, document, console, URL, setTimeout, clearTimeout };
    vm.createContext(context);
    vm.runInContext(SOURCE, context);
    const api = context.window.GeoAssets ?? context.GeoAssets;
    assert.ok(api && api.mapToolShortcuts, 'geoassets.js exports GeoAssets.mapToolShortcuts');
    const keydowns = () => listeners.filter(l => l.type === 'keydown');
    const fire = event => { for (const l of keydowns()) l.handler(event); };
    return { shortcuts: api.mapToolShortcuts, keydowns, fire };
}

/** An element whose `closest` matches the given selectors (its own and its ancestors'). */
function element(...selectors) {
    return {
        isContentEditable: false,
        closest(list) {
            return list.split(',').map(s => s.trim()).some(s => selectors.includes(s)) ? {} : null;
        }
    };
}

const BODY = element();

/** A keydown event; `prevented` records preventDefault. */
function key(name, init = {}) {
    const event = {
        key: name, ctrlKey: false, metaKey: false, altKey: false, shiftKey: false, isComposing: false, defaultPrevented: false,
        target: BODY, prevented: false, ...init
    };
    event.preventDefault = () => { event.prevented = true; event.defaultPrevented = true; };
    return event;
}

/** A DotNetObjectReference double recording invokeMethodAsync. */
function dotNetRef() {
    const calls = [];
    return { calls, invokeMethodAsync(method, ...args) { calls.push([method, ...args]); return Promise.resolve(); } };
}

test('shortcutOf names n, s, d and Escape, case-insensitively', () => {
    const { shortcuts } = load();

    assert.equal(shortcuts.shortcutOf(key('n')), 'n');
    assert.equal(shortcuts.shortcutOf(key('N')), 'n');
    assert.equal(shortcuts.shortcutOf(key('s')), 's');
    assert.equal(shortcuts.shortcutOf(key('S', { shiftKey: true })), 's');
    assert.equal(shortcuts.shortcutOf(key('d')), 'd');
    assert.equal(shortcuts.shortcutOf(key('D')), 'd');
    assert.equal(shortcuts.shortcutOf(key('Escape')), 'escape');
});

test('shortcutOf leaves every other key alone', () => {
    const { shortcuts } = load();

    for (const other of ['a', 'x', 'Enter', ' ', 'ArrowLeft', 'Tab', 'Delete', '', undefined])
        assert.equal(shortcuts.shortcutOf(key(other)), null, `'${other}' is not a shortcut`);
});

test('shortcutOf leaves chords alone', () => {
    const { shortcuts } = load();

    assert.equal(shortcuts.shortcutOf(key('s', { ctrlKey: true })), null, 'Ctrl+S');
    assert.equal(shortcuts.shortcutOf(key('d', { metaKey: true })), null, 'Cmd+D');
    assert.equal(shortcuts.shortcutOf(key('n', { altKey: true })), null, 'Alt+N');
    assert.equal(shortcuts.shortcutOf(key('Escape', { ctrlKey: true })), null, 'Ctrl+Esc');
});

test('shortcutOf leaves keys typed into text fields, the properties form, dialogs and the bar\'s menus alone', () => {
    const { shortcuts } = load();

    for (const where of ['input', 'textarea', 'select', '[contenteditable]', '.properties-panel', '.modal', '.map-tool-menu'])
        assert.equal(shortcuts.shortcutOf(key('n', { target: element(where) })), null, `n inside ${where}`);

    const editable = { ...element(), isContentEditable: true };
    assert.equal(shortcuts.shortcutOf(key('s', { target: editable })), null, 'a contenteditable element');
    assert.equal(shortcuts.shortcutOf(key('Escape', { target: element('input') })), null, 'Esc in a text field');
});

test('shortcutOf works on the map and on the bar itself', () => {
    const { shortcuts } = load();

    assert.equal(shortcuts.shortcutOf(key('d', { target: element('.map-area') })), 'd');
    assert.equal(shortcuts.shortcutOf(key('s', { target: element('.map-tool-bar', 'button') })), 's');
});

test('shortcutOf ignores a key another handler already handled, an IME composition and no event', () => {
    const { shortcuts } = load();

    assert.equal(shortcuts.shortcutOf(key('n', { defaultPrevented: true })), null);
    assert.equal(shortcuts.shortcutOf(key('n', { isComposing: true })), null);
    assert.equal(shortcuts.shortcutOf(null), null);
});

test('attach listens to document keydowns and calls OnMapToolShortcutFromJs with the key and whether a gesture is in progress', async () => {
    const { shortcuts, keydowns, fire } = load();
    const ref = dotNetRef();

    shortcuts.attach(ref, 'geoassets-map');
    assert.equal(keydowns().length, 1, 'one keydown listener per map');

    fire(key('S'));
    fire(key('Escape'));
    fire(key('x'));
    fire(key('d', { target: element('input') }));

    assert.deepEqual(ref.calls, [
        ['OnMapToolShortcutFromJs', 's', false],
        ['OnMapToolShortcutFromJs', 'escape', false]
    ]);
});

test('n, s and d are kept from the page; Escape is not', () => {
    const { shortcuts, fire } = load();
    shortcuts.attach(dotNetRef(), 'geoassets-map');

    const letters = ['n', 's', 'd'].map(k => key(k));
    for (const e of letters) fire(e);
    const escape = key('Escape');
    fire(escape);
    const other = key('x');
    fire(other);

    assert.ok(letters.every(e => e.prevented), 'preventDefault for n/s/d');
    assert.equal(escape.prevented, false, 'Escape still reaches the map\'s own handlers');
    assert.equal(other.prevented, false);
});

test('attaching the same map again replaces its listener; detach removes it', () => {
    const { shortcuts, keydowns, fire } = load();
    const first = dotNetRef();
    const second = dotNetRef();

    shortcuts.attach(first, 'geoassets-map');
    shortcuts.attach(second, 'geoassets-map');
    assert.equal(keydowns().length, 1);
    fire(key('n'));
    assert.equal(first.calls.length, 0);
    assert.equal(second.calls.length, 1);

    shortcuts.detach('geoassets-map');
    assert.equal(keydowns().length, 0);
    fire(key('n'));
    assert.equal(second.calls.length, 1, 'nothing is called once detached');
});

test('each map div has its own listener, and detaching one leaves the other', () => {
    const { shortcuts, keydowns } = load();

    shortcuts.attach(dotNetRef(), 'map-a');
    shortcuts.attach(dotNetRef(), 'map-b');
    assert.equal(keydowns().length, 2);

    shortcuts.detach('map-a');
    assert.equal(keydowns().length, 1);
    shortcuts.detach('map-unknown');
    assert.equal(keydowns().length, 1);
});

test('the shortcuts rest while their map div is hidden (display:none) and work again once it is shown', () => {
    const elements = { 'geoassets-map': [] };
    const { shortcuts, fire } = load(elements);
    const ref = dotNetRef();
    shortcuts.attach(ref, 'geoassets-map');

    const hidden = key('n');
    fire(hidden);
    fire(key('Escape'));

    assert.deepEqual(ref.calls, [], 'a hidden map takes no shortcut');
    assert.equal(hidden.prevented, false, 'the page keeps its key while the map is hidden');

    elements['geoassets-map'] = [{ width: 800, height: 600 }];
    fire(key('n'));

    assert.deepEqual(ref.calls, [['OnMapToolShortcutFromJs', 'n', false]]);
});

test('a map div not in the document does not stop the shortcuts', () => {
    const { shortcuts, fire } = load({});
    const ref = dotNetRef();
    shortcuts.attach(ref, 'geoassets-map');

    fire(key('d'));

    assert.deepEqual(ref.calls, [['OnMapToolShortcutFromJs', 'd', false]]);
});
