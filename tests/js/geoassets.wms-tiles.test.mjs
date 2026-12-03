// XD01-529 — a WMS layer's GetMap tiles over the wire. The WMS provider (GeoAssets.Provider.WMS) only describes its
// endpoint; the tiles are fetched by geoassets.js (XD01-96 token, XD01-473 X-Tenant-Domain): fetchWmsTile behind
// AuthenticatedWmsLayer.createTile. geoassets.js is evaluated in a node:vm context with just enough of Leaflet and the DOM
// for that prototype to be captured, and its createTile driven against a local HTTP server serving a PNG and the faults.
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

/** AuthenticatedWmsLayer's prototype (the object handed to L.TileLayer.WMS.extend), and the elements its tiles create. */
function loadWmsLayer() {
    let wms = null;
    const elements = [];
    const L = {
        TileLayer: { extend: () => function () { }, WMS: { extend: proto => { wms = proto; return function () { }; } } },
        DomEvent: { on() { } },
        Util: { bind: (fn, obj, ...args) => fn.bind(obj, ...args) }
    };
    const document = {
        addEventListener() { },
        createElement() {
            const element = { attributes: {}, setAttribute(name, value) { this.attributes[name] = value; }, srcSet: null };
            Object.defineProperty(element, 'src', { set(value) { element.srcSet?.(value); }, get() { return undefined; } });
            elements.push(element);
            return element;
        }
    };
    const context = { window: {}, L, document, console, URL, fetch, AbortController, Blob, setTimeout, clearTimeout };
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

/**
 * Creates one tile of a layer at `url` and settles with what became of it: { src } once the tile is handed an image URL,
 * { error } once Leaflet's done callback reports a failure, or { pending } after `settleMs` without either.
 */
function createTile(url, tileAccess, headers, settleMs = 4000) {
    return new Promise(resolve => {
        const layer = { getTileUrl: () => url, _geoTileAccess: tileAccess, _geoTileHeaders: headers, _tileOnLoad() { }, _tileOnError() { } };
        const timer = setTimeout(() => resolve({ pending: true, tile }), settleMs);
        const tile = WMS.createTile.call(layer, { x: 0, y: 0, z: 0 }, (error) => { clearTimeout(timer); resolve({ error, tile }); });
        tile.srcSet = src => { clearTimeout(timer); resolve({ src, tile }); };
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

test('a slow tile has no client timeout: it stays pending until Leaflet unloads it, which aborts the request', async () => {
    const result = await createTile(server.url('slow'), access(), { 'X-Tenant-Domain': SILO }, 500);
    assert.equal(result.pending, true);
    result.tile._geoAbort.abort();
    await new Promise(resolve => setTimeout(resolve, 200));
    assert.equal(server.requests.at(-1).aborted, true);
});

for (const [name, contentType] of [['html', 'text/html'], ['exception', 'application/vnd.ogc.se_xml']]) {
    test(`a 200 ${contentType} body is not checked: it is handed to the image as an object URL`, async () => {
        const result = await createTile(server.url(name), access(), { 'X-Tenant-Domain': SILO });
        assert.match(result.src, /^blob:/, 'the browser then fails to decode it and Leaflet reports a tile error');
    });
}
