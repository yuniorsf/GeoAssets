// XD01-529 — a WMS layer's GetMap tiles over the wire. The WMS provider (GeoAssets.Provider.WMS) only describes its
// endpoint; the tiles are fetched by geoassets.js (XD01-96 token, XD01-473 X-Tenant-Domain): fetchWmsTile behind
// AuthenticatedWmsLayer.createTile. geoassets.js is evaluated in a node:vm context with just enough of Leaflet and the DOM
// for that prototype to be captured, and its createTile driven against a local HTTP server serving a PNG and the faults.
// XD01-547: a 200 answer that is not an image (a ServiceException, an HTML page) fails the tile, and a tile fetch times
// out after 30 s — the context's timers record that tile timer (TILE_TIMEOUT_MS) and can fire it early.
// XD01-587: a plain image tile (no token, no tenant header) stays an <img> the browser loads, and gets the same 30 s
// timeout: armed until the image's load or error event (the fake DomEvent keeps each tile's listeners, `fire` runs them).
// Node's own test runner, no npm dependency — run by GeoAssets.Provider.Integration.Tests (WmsTileFetchWireTests) or:
//   node --test tests/js/geoassets.wms-tiles.test.mjs
import test from 'node:test';
import assert from 'node:assert/strict';
import http from 'node:http';
import vm from 'node:vm';
import { readFileSync } from 'node:fs';

const SOURCE = readFileSync(new URL('../../apps/GeoAssets.Shared/wwwroot/js/geoassets.js', import.meta.url), 'utf8');
// A 1×1 transparent PNG.
const PNG = Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNkYPhfDwAChwGA60e6kgAAAABJRU5ErkJggg==', 'base64');
const SILO = 'coelba.local';
const TILE_TIMEOUT_MS = 30_000;
// Leaflet's L.Util.emptyImageUrl, what an aborted tile is pointed at.
const EMPTY_IMAGE = 'data:image/gif;base64,R0lGODlhAQABAAD/ACwAAAAAAQABAAACADs=';

/**
 * The tile timers geoassets.js arms (setTimeout with TILE_TIMEOUT_MS): every delay asked for, the timers still armed, and
 * — when fireAfterMs is set — how soon they fire instead.
 */
const tileTimers = { delays: [], armed: new Set(), fireAfterMs: null };

function contextSetTimeout(fn, ms, ...args) {
    if (ms !== TILE_TIMEOUT_MS) return setTimeout(fn, ms, ...args);
    tileTimers.delays.push(ms);
    const handle = setTimeout(() => { tileTimers.armed.delete(handle); fn(...args); }, tileTimers.fireAfterMs ?? ms);
    tileTimers.armed.add(handle);
    return handle;
}

function contextClearTimeout(handle) {
    tileTimers.armed.delete(handle);
    clearTimeout(handle);
}

/** AuthenticatedWmsLayer's prototype (the object handed to L.TileLayer.WMS.extend), and the elements its tiles create. */
function loadWmsLayer() {
    let wms = null;
    const elements = [];
    const L = {
        TileLayer: { extend: () => function () { }, WMS: { prototype: { initialize() { } }, extend: proto => { wms = proto; return function () { }; } } },
        DomEvent: {
            on(element, types, handler) {
                for (const type of types.split(' ')) (element.listeners[type] ??= []).push(handler);
            }
        },
        Util: { bind: (fn, obj, ...args) => fn.bind(obj, ...args), emptyImageUrl: EMPTY_IMAGE }
    };
    const document = {
        addEventListener() { },
        createElement() {
            const element = {
                attributes: {}, setAttribute(name, value) { this.attributes[name] = value; }, srcSet: null, srcs: [], listeners: {},
                fire(type) { for (const handler of this.listeners[type] ?? []) handler({ type }); }
            };
            Object.defineProperty(element, 'src', { set(value) { element.srcs.push(value); element.srcSet?.(value); }, get() { return element.srcs.at(-1); } });
            elements.push(element);
            return element;
        }
    };
    const context = { window: {}, L, document, console, URL, fetch, AbortController, Blob, setTimeout: contextSetTimeout, clearTimeout: contextClearTimeout };
    vm.createContext(context);
    vm.runInContext(SOURCE, context);
    assert.ok(wms && typeof wms.createTile === 'function', 'geoassets.js extends L.TileLayer.WMS with createTile');
    return wms;
}

const WMS = loadWmsLayer();

/** A tile's access answer as createWmsTileAccess hands it: no token needed, or bearer tokens in turn (a 401 asks again). */
function access(...tokens) {
    if (tokens.length === 0) return { get: () => Promise.resolve({ requiresToken: false }), reject() { } };
    let generation = 0;
    const rejected = [];
    return {
        rejected,
        get: () => Promise.resolve({ requiresToken: true, accessToken: tokens[Math.min(generation, tokens.length - 1)], generation: ++generation }),
        reject: refused => rejected.push(refused)
    };
}

/** A layer at `url` built by AuthenticatedWmsLayer's initialize, with `unload(tile)` firing its tileunload as Leaflet does. */
function wmsLayer(url, tileAccess, headers) {
    const handlers = [];
    // _tileOnLoad/_tileOnError as Leaflet's: the tile is done, with the image's error event when it failed.
    const layer = {
        getTileUrl: () => url, _tileOnLoad(done, tile) { done(null, tile); }, _tileOnError(done, tile, e) { done(e, tile); },
        on: (_events, handler) => handlers.push(handler)
    };
    WMS.initialize.call(layer, url, {}, tileAccess, headers);
    layer.unload = tile => handlers.forEach(handler => handler({ tile }));
    return layer;
}

/**
 * Creates one tile of a layer at `url` and settles with what became of it: { src } once the tile is handed an image URL,
 * { error } once Leaflet's done callback reports a failure, or { pending } after `settleMs` without either. `dones` keeps
 * every done call's error (null for a load), also those after the tile settled.
 */
function createTile(url, tileAccess, headers, settleMs = 4000) {
    return new Promise(resolve => {
        const layer = wmsLayer(url, tileAccess, headers);
        const dones = [];
        const timer = setTimeout(() => resolve({ pending: true, tile, layer, dones }), settleMs);
        const tile = WMS.createTile.call(layer, { x: 0, y: 0, z: 0 }, (error) => { dones.push(error); clearTimeout(timer); resolve({ error, tile, layer, dones }); });
        tile.srcSet = src => { clearTimeout(timer); resolve({ src, tile, layer, dones }); };
    });
}

/** A WMS server: GET /wms?…&case=<name> answers that case; every request kept with its headers. */
async function startServer() {
    const requests = [];
    const tokensSeen = [];
    const server = http.createServer((req, res) => {
        const url = new URL(req.url, 'http://localhost');
        const record = { case: url.searchParams.get('case'), headers: req.headers, aborted: false };
        requests.push(record);
        req.on('close', () => { if (!res.writableEnded) record.aborted = true; });
        switch (record.case) {
            case 'ok':
                res.writeHead(200, { 'Content-Type': 'image/png' }).end(PNG);
                return;
            case 'refresh': {
                tokensSeen.push(req.headers.authorization);
                if (req.headers.authorization === 'Bearer expired') res.writeHead(401).end();
                else res.writeHead(200, { 'Content-Type': 'image/png' }).end(PNG);
                return;
            }
            case 'unauthorized':
                res.writeHead(401).end();
                return;
            case '429':
                res.writeHead(429, { 'Retry-After': '2', 'Content-Type': 'application/problem+json' }).end('{"code":"rate-limit.exceeded"}');
                return;
            case '502':
            case '504':
                res.writeHead(Number(record.case)).end();
                return;
            case 'reset':
                req.socket.resetAndDestroy();
                return;
            case 'slow':
                setTimeout(() => { if (!res.destroyed) res.writeHead(200, { 'Content-Type': 'image/png' }).end(PNG); }, 10_000).unref();
                return;
            case 'html':
                res.writeHead(200, { 'Content-Type': 'text/html' }).end('<html><body>ServiceException</body></html>');
                return;
            case 'exception':
                res.writeHead(200, { 'Content-Type': 'application/vnd.ogc.se_xml' })
                    .end('<?xml version="1.0"?><ServiceExceptionReport version="1.1.1"><ServiceException code="LayerNotDefined"/></ServiceExceptionReport>');
                return;
            case 'exception-text-xml':
                res.writeHead(200, { 'Content-Type': 'text/xml; charset=UTF-8' })
                    .end('<?xml version="1.0" encoding="UTF-8"?>\n<ServiceExceptionReport version="1.3.0" xmlns="http://www.opengis.net/ogc">\n  <ServiceException>\n    Could not find layer geoassets:nope\n  </ServiceException>\n</ServiceExceptionReport>');
                return;
            case 'exception-ows':
                res.writeHead(200, { 'Content-Type': 'application/xml' })
                    .end('<ows:ExceptionReport xmlns:ows="http://www.opengis.net/ows/1.1" version="2.0.0"><ows:Exception exceptionCode="InvalidParameterValue" locator="format"/></ows:ExceptionReport>');
                return;
            case 'exception-untyped':
                res.writeHead(200).end('  <?xml version="1.0"?><ServiceExceptionReport><ServiceException code="InvalidFormat"/></ServiceExceptionReport>');
                return;
            case 'exception-octet-stream':
                res.writeHead(200, { 'Content-Type': 'application/octet-stream' })
                    .end('<ServiceExceptionReport><ServiceException code="InvalidSRS"/></ServiceExceptionReport>');
                return;
            case 'json':
                res.writeHead(200, { 'Content-Type': 'application/json; charset=utf-8' }).end('{"error":"no such layer"}');
                return;
            case 'png-8bit':
                res.writeHead(200, { 'Content-Type': 'image/png; mode=8bit' }).end(PNG);
                return;
            case 'jpeg-charset':
                res.writeHead(200, { 'Content-Type': 'IMAGE/JPEG;charset=binary' }).end(PNG);
                return;
            case 'png-untyped':
                res.writeHead(200).end(PNG);
                return;
            case 'png-octet-stream':
                res.writeHead(200, { 'Content-Type': 'application/octet-stream' }).end(PNG);
                return;
            default:
                res.writeHead(400).end();
        }
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const base = `http://127.0.0.1:${server.address().port}/wms?SERVICE=WMS&REQUEST=GetMap&LAYERS=geoassets:feature&FORMAT=image/png`;
    return {
        requests, tokensSeen, url: name => `${base}&case=${name}`,
        close: () => new Promise(resolve => { server.closeAllConnections(); server.close(resolve); })
    };
}

const server = await startServer();
test.after(() => server.close());

test('a layer that needs no token and names no silo is a plain image request — nothing is fetched', async () => {
    const before = server.requests.length;
    const result = await createTile(server.url('ok'), access(), null);
    assert.equal(result.src, server.url('ok'));
    assert.equal(server.requests.length, before);
    result.tile.fire('load');
    assert.deepEqual(result.dones, [null]);
});

test('a plain image keeps the 30 s timeout armed until it loads (XD01-587)', async () => {
    const result = await createTile(server.url('ok'), access(), null);
    assert.equal(result.src, server.url('ok'));
    assert.equal(tileTimers.delays.at(-1), TILE_TIMEOUT_MS, 'the timeout armed is 30 s');
    assert.equal(tileTimers.armed.size, 1, 'the timeout is armed while the browser loads the image');
    result.tile.fire('load');
    assert.equal(tileTimers.armed.size, 0, 'a loaded image clears it');
    assert.deepEqual(result.dones, [null], 'the tile is done once, without an error');
});

test('a plain image the browser cannot decode (a ServiceException, an HTML page) fails the tile, unnamed, and clears its timer (XD01-587)', async () => {
    const result = await createTile(server.url('exception'), access(), null);
    assert.equal(result.src, server.url('exception'));
    result.tile.fire('error');
    assert.equal(tileTimers.armed.size, 0);
    assert.equal(result.dones.length, 1);
    assert.equal(result.dones[0].type, 'error', 'Leaflet\'s tileerror carries the image\'s error event');
});

test('a plain image that does not load within 30 s is cancelled and fails the tile, once (XD01-587)', async () => {
    tileTimers.fireAfterMs = 300;
    try {
        const result = await createTile(server.url('slow'), access(), null);
        assert.equal(result.src, server.url('slow'));
        for (let waited = 0; result.dones.length === 0 && waited < 3000; waited += 50) await new Promise(resolve => setTimeout(resolve, 50));
        assert.equal(result.dones.length, 1);
        assert.equal(result.dones[0]?.message, 'The tile request timed out after 30 s.');
        assert.equal(result.tile.src, EMPTY_IMAGE, 'the image\'s request is cancelled as Leaflet cancels a tile');
        assert.equal(tileTimers.armed.size, 0);
        result.tile.fire('load');
        assert.equal(result.dones.length, 1, 'the empty image replacing it loads unheard');
    } finally {
        tileTimers.fireAfterMs = null;
    }
});

test('a plain image unloaded before it loads clears its timer silently (XD01-587)', async () => {
    const result = await createTile(server.url('slow'), access(), null);
    assert.equal(tileTimers.armed.size, 1);
    result.layer.unload(result.tile);
    assert.equal(tileTimers.armed.size, 0);
    assert.deepEqual(result.dones, []);
});

test('a silo layer fetches its GetMap tile with X-Tenant-Domain and shows it as an object URL', async () => {
    const result = await createTile(server.url('ok'), access(), { 'X-Tenant-Domain': SILO });
    assert.match(result.src, /^blob:/);
    const request = server.requests.at(-1);
    assert.equal(request.headers['x-tenant-domain'], SILO);
    assert.equal(request.headers.authorization, undefined);
});

test('a layer that needs a token sends it as a bearer header, never in the URL', async () => {
    const result = await createTile(server.url('ok'), access('t1'), { 'X-Tenant-Domain': SILO });
    assert.match(result.src, /^blob:/);
    const request = server.requests.at(-1);
    assert.equal(request.headers.authorization, 'Bearer t1');
    assert.equal(request.headers['x-tenant-domain'], SILO);
});

test('a 401 asks for a new token and retries once', async () => {
    const result = await createTile(server.url('refresh'), access('expired', 'fresh'), null);
    assert.match(result.src, /^blob:/);
    assert.deepEqual(server.tokensSeen, ['Bearer expired', 'Bearer fresh']);
});

test('a second 401 fails the tile and stops asking for that answer', async () => {
    const before = server.requests.length;
    const tileAccess = access('a', 'b');
    const result = await createTile(server.url('unauthorized'), tileAccess, null);
    assert.equal(result.error.message, 'The tile request failed with HTTP 401.');
    assert.equal(server.requests.length - before, 2);
    assert.equal(tileAccess.rejected.length, 1);
});

for (const status of ['429', '502', '504']) {
    test(`a ${status} fails the tile once, with no retry (Retry-After is not honoured)`, async () => {
        const before = server.requests.length;
        const result = await createTile(server.url(status), access(), { 'X-Tenant-Domain': SILO });
        assert.equal(result.error.message, `The tile request failed with HTTP ${status}.`);
        assert.equal(server.requests.length - before, 1);
    });
}

test('a reset connection fails the tile with the fetch error', async () => {
    const result = await createTile(server.url('reset'), access(), { 'X-Tenant-Domain': SILO });
    assert.ok(result.error, 'done is called with an error');
    assert.equal(result.error.name, 'TypeError');
    assert.equal(result.error.message, 'fetch failed');
});

test('a slow tile times out after 30 s: the request is aborted and the tile fails (Leaflet\'s tileerror)', async () => {
    tileTimers.fireAfterMs = 300;
    try {
        const result = await createTile(server.url('slow'), access(), { 'X-Tenant-Domain': SILO });
        assert.equal(result.error?.message, 'The tile request timed out after 30 s.');
        assert.equal(tileTimers.delays.at(-1), TILE_TIMEOUT_MS, 'the timeout armed is 30 s');
        assert.equal(result.tile._geoAbort, null);
        await new Promise(resolve => setTimeout(resolve, 200));
        assert.equal(server.requests.at(-1).aborted, true);
    } finally {
        tileTimers.fireAfterMs = null;
    }
});

test('a slow tile unloaded before its timeout aborts the request silently and clears its timer', async () => {
    let failed = null;
    const result = await createTile(server.url('slow'), access(), { 'X-Tenant-Domain': SILO }, 500);
    assert.equal(result.pending, true);
    assert.equal(tileTimers.armed.size, 1, 'the tile\'s timeout is armed while it loads');
    result.layer._tileOnError = () => { failed = true; };
    result.layer.unload(result.tile);
    assert.equal(tileTimers.armed.size, 0, 'unloading clears the timer');
    await new Promise(resolve => setTimeout(resolve, 200));
    assert.equal(server.requests.at(-1).aborted, true);
    assert.equal(failed, null);
});

test('the timer is cleared once a tile is shown, fails, or is a plain image that loaded', async () => {
    const shown = await createTile(server.url('ok'), access(), { 'X-Tenant-Domain': SILO });
    assert.match(shown.src, /^blob:/);
    assert.equal(tileTimers.armed.size, 0);
    const failed = await createTile(server.url('502'), access(), { 'X-Tenant-Domain': SILO });
    assert.equal(failed.error.message, 'The tile request failed with HTTP 502.');
    assert.equal(tileTimers.armed.size, 0);
    const refused = await createTile(server.url('exception'), access(), { 'X-Tenant-Domain': SILO });
    assert.ok(refused.error);
    assert.equal(tileTimers.armed.size, 0);
    const direct = await createTile(server.url('ok'), access(), null);
    assert.equal(direct.src, server.url('ok'));
    assert.equal(tileTimers.armed.size, 1, 'a plain image\'s timer runs until the image loads (XD01-587)');
    direct.tile.fire('load');
    assert.equal(tileTimers.armed.size, 0);
});

for (const [name, contentType, message] of [
    ['html', 'text/html', 'The tile request answered text/html instead of an image.'],
    ['exception', 'application/vnd.ogc.se_xml', 'The WMS server answered a ServiceException (LayerNotDefined) instead of an image.'],
    ['exception-text-xml', 'text/xml; charset=UTF-8', 'The WMS server answered a ServiceException (Could not find layer geoassets:nope) instead of an image.'],
    ['exception-ows', 'application/xml', 'The WMS server answered a ServiceException (InvalidParameterValue) instead of an image.'],
    ['exception-untyped', 'no Content-Type', 'The WMS server answered a ServiceException (InvalidFormat) instead of an image.'],
    ['exception-octet-stream', 'application/octet-stream', 'The WMS server answered a ServiceException (InvalidSRS) instead of an image.'],
    ['json', 'application/json; charset=utf-8', 'The tile request answered application/json instead of an image.'],
]) {
    test(`a 200 ${contentType} body that is not an image fails the tile (Leaflet's tileerror), with no object URL`, async () => {
        const result = await createTile(server.url(name), access(), { 'X-Tenant-Domain': SILO });
        assert.equal(result.src, undefined);
        assert.equal(result.error?.message, message);
        assert.equal(result.tile._geoObjectUrl, undefined);
    });
}

for (const [name, contentType] of [
    ['png-8bit', 'image/png; mode=8bit'],
    ['jpeg-charset', 'IMAGE/JPEG;charset=binary'],
    ['png-untyped', 'no Content-Type (sniffed)'],
    ['png-octet-stream', 'application/octet-stream (sniffed)'],
]) {
    test(`a 200 ${contentType} image is shown as an object URL`, async () => {
        const result = await createTile(server.url(name), access(), { 'X-Tenant-Domain': SILO });
        assert.match(result.src, /^blob:/);
    });
}
