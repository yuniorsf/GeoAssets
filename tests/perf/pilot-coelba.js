// XD01-558: COELBA's tile and API latency through the gateway on the running local stack (not the isolated test stack of
// spatial-load.js): the COELBA silo's real METROPOLITANA data around Salvador, at a constant arrival rate, against the
// budgets of docs/perf/spatial-load-budgets.md, with the gateway's production buckets (docs/perf/gateway-rate-limits.md)
// left as they are — so a 429 is a failure here. Record: docs/perf/XD01-558-pilot-rehearsal-perf.md.
//
// The bearer token is read from a file (PERF_TOKEN_FILE, mounted into the k6 container), never from the command line.
// PERF_CALLER says whose token it is, which decides what the requests can measure:
//   service  a GeoAssets.ServiceCaller client-credentials token (no password involved). It has no organization, so the
//            silo's tiles and bounds answer it the shared rows only (empty in COELBA): what it measures on COELBA's data
//            is the API read a vertical makes, GET /api/geoassets/organizations/{COELBA}/features/{id} (byid). Its tile
//            requests still cross the gateway, the token validation, the tile route and the tile cache, so they are kept
//            as the tile path's envelope (tiles_envelope), not as COELBA's tile budget.
//   member   a COELBA member's token, making the map's own reads of the silo (XD01-605: what the rehearsal's browsers sent
//            it, MapLibre mode): tiles, style (its style.json), metadata (asset-types, layers, layer-rules,
//            features/write-access, read when the entry connects) and byid (GET /api/geoassets/features/{id}, a click):
//            the gate's real tile and API numbers. The map never reads a silo's features/bounds or WFS (a silo is drawn
//            from tiles only), so those two classes run only when PERF_MEMBER_EXTRA names them (bounds,wfs): they are
//            measured and held to their budgets then, but the pilot's gate does not include them.
// Every request goes to the gateway: the silo's tiles under /silos/coelba.local/tiles/… (from its style.json), the API
// and WFS with X-Tenant-Domain: coelba.local.
import http from 'k6/http';
import exec from 'k6/execution';
import { check, fail } from 'k6';

const GATEWAY_URL = (__ENV.PERF_GATEWAY_URL || 'http://gateway:8080').replace(/\/$/, '');
const SILO_DOMAIN = __ENV.PERF_SILO_DOMAIN || 'coelba.local';
const SILO_ORGANIZATION_ID = __ENV.PERF_SILO_ORGANIZATION_ID || 'dac0be00-5d01-4bab-b499-8a9f000154d2';
const CALLER = __ENV.PERF_CALLER || 'service';
const TOKEN = open(__ENV.PERF_TOKEN_FILE || '/secrets/token').trim();
const POLE_IDS = JSON.parse(open(__ENV.PERF_POLE_IDS_FILE || '/data/pole-ids.json'));
const DURATION = __ENV.PERF_DURATION || '60s';
const WARMUP = __ENV.PERF_WARMUP || '15s';
const POLE_TYPE = '00000000-0000-0000-0000-000000000004';

// Salvador (METROPOLITANA), where the silo holds ≈ 290,000 features.
const AREA = { minLon: -38.53, minLat: -13.01, maxLon: -38.40, maxLat: -12.90 };

if (CALLER !== 'service' && CALLER !== 'member') fail(`PERF_CALLER is service or member (got '${CALLER}')`);

function envNumber(name, fallback) {
  const raw = __ENV[name];
  if (raw === undefined || raw === '') return fallback;
  const value = Number(raw);
  if (!Number.isFinite(value)) fail(`${name} must be a number (got '${raw}')`);
  return value;
}

// Requests per second in the measured window — the spatial-load profile's rates (one map session's peak, ×3–5).
const MEMBER_EXTRA = (__ENV.PERF_MEMBER_EXTRA || '').split(',').map(c => c.trim()).filter(c => c !== '');
for (const cls of MEMBER_EXTRA) {
  if (cls !== 'bounds' && cls !== 'wfs') fail(`PERF_MEMBER_EXTRA lists bounds and/or wfs (got '${cls}')`);
}

const RATES = CALLER === 'service'
  ? { byid: envNumber('PERF_RATE_BYID', 5), tiles_envelope: envNumber('PERF_RATE_TILES', 30) }
  : Object.assign({
    // The API classes share the caller's api bucket (10/s refill): 5/s keeps one caller inside it.
    byid: envNumber('PERF_RATE_BYID', 3),
    metadata: envNumber('PERF_RATE_METADATA', 1),
    style: envNumber('PERF_RATE_STYLE', 1),
    tiles: envNumber('PERF_RATE_TILES', 30),
  },
  MEMBER_EXTRA.includes('bounds') ? { bounds: envNumber('PERF_RATE_BOUNDS', 5) } : {},
  MEMBER_EXTRA.includes('wfs') ? { wfs: envNumber('PERF_RATE_WFS', 3) } : {});

// docs/perf/spatial-load-budgets.md: bounds and wfs 75/250 ms, tiles 50/200 ms (p95/p99). A read by id, the style and
// the metadata reads have no budget of their own there; they are held to the bounds budget, the tighter of the API ones.
const BUDGETS = {
  byid: { p95: envNumber('PERF_BUDGET_BYID_P95_MS', 75), p99: envNumber('PERF_BUDGET_BYID_P99_MS', 250) },
  metadata: { p95: envNumber('PERF_BUDGET_METADATA_P95_MS', 75), p99: envNumber('PERF_BUDGET_METADATA_P99_MS', 250) },
  style: { p95: envNumber('PERF_BUDGET_STYLE_P95_MS', 75), p99: envNumber('PERF_BUDGET_STYLE_P99_MS', 250) },
  bounds: { p95: envNumber('PERF_BUDGET_BOUNDS_P95_MS', 75), p99: envNumber('PERF_BUDGET_BOUNDS_P99_MS', 250) },
  tiles: { p95: envNumber('PERF_BUDGET_TILES_P95_MS', 50), p99: envNumber('PERF_BUDGET_TILES_P99_MS', 200) },
  tiles_envelope: { p95: envNumber('PERF_BUDGET_TILES_P95_MS', 50), p99: envNumber('PERF_BUDGET_TILES_P99_MS', 200) },
  wfs: { p95: envNumber('PERF_BUDGET_WFS_P95_MS', 75), p99: envNumber('PERF_BUDGET_WFS_P99_MS', 250) },
};
const MAX_ERROR_RATE = envNumber('PERF_MAX_ERROR_RATE', 0.01);

function seconds(duration) {
  const match = /^(\d+)(s|m)$/.exec(duration);
  if (!match) fail(`durations are whole seconds or minutes, e.g. 60s or 2m (got '${duration}')`);
  return Number(match[1]) * (match[2] === 'm' ? 60 : 1);
}

function buildOptions() {
  const scenarios = {};
  const thresholds = {
    'checks{phase:measure}': [`rate>${1 - MAX_ERROR_RATE}`],
    // The gateway's production buckets stay on: one 429 fails the run (docs/perf/gateway-rate-limits.md).
    'http_reqs{status:429}': ['count<1'],
  };
  let planned = 0;
  for (const cls of Object.keys(RATES)) {
    const rate = RATES[cls];
    if (!(rate > 0)) continue;
    const maxVUs = Math.max(8, Math.ceil(rate * 2));
    scenarios[`${cls}_warmup`] = {
      executor: 'constant-arrival-rate', exec: cls, rate: Math.max(1, Math.round(rate / 5)), timeUnit: '1s',
      duration: WARMUP, preAllocatedVUs: 2, maxVUs, tags: { endpoint: cls, phase: 'warmup' },
    };
    scenarios[`${cls}_measure`] = {
      executor: 'constant-arrival-rate', exec: cls, rate, timeUnit: '1s', duration: DURATION, startTime: WARMUP,
      preAllocatedVUs: Math.max(2, Math.ceil(rate / 2)), maxVUs, tags: { endpoint: cls, phase: 'measure' },
    };
    planned += rate * seconds(DURATION);
    const filter = `endpoint:${cls},phase:measure`;
    thresholds[`http_req_duration{${filter}}`] = [`p(95)<${BUDGETS[cls].p95}`, `p(99)<${BUDGETS[cls].p99}`];
    thresholds[`http_req_failed{${filter}}`] = [`rate<${MAX_ERROR_RATE}`];
  }
  thresholds.dropped_iterations = [`count<=${Math.floor(planned * MAX_ERROR_RATE)}`];
  return {
    scenarios,
    thresholds,
    setupTimeout: '2m',
    summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
  };
}

export const options = buildOptions();

http.setResponseCallback(http.expectedStatuses(200, 204));

function headers(extra) {
  return Object.assign({ Authorization: `Bearer ${TOKEN}` }, extra || {});
}

const SILO = { 'X-Tenant-Domain': SILO_DOMAIN };

export function setup() {
  const path = `/silos/${SILO_DOMAIN}/tiles/style.json`;
  const res = http.get(`${GATEWAY_URL}${path}`, { headers: headers(), tags: { phase: 'setup' } });
  if (res.status !== 200) fail(`${path}: ${res.status} ${String(res.body).slice(0, 200)}`);
  const style = res.json();
  const source = Object.keys(style.sources || {})
    .map(id => Object.assign({ id }, style.sources[id]))
    .find(s => s.type === 'vector' && Array.isArray(s.tiles) && s.tiles.length > 0);
  if (!source) fail(`${path} has no vector source`);
  const template = source.tiles[0].replace(/^https?:\/\/[^/]+/, '');
  const zooms = [12, 13, 14, 15, 16].filter(z => z >= (source.minzoom || 0) && z <= (source.maxzoom === undefined ? 22 : source.maxzoom));
  if (zooms.length === 0) fail(`the vector source ${source.id} has no zoom in 12-16`);
  return { template, zooms };
}

// mulberry32, one stream per (scenario, iteration): two runs send the same sequence.
function prng(seed) {
  let a = seed >>> 0;
  return () => {
    a = (a + 0x6D2B79F5) >>> 0;
    let t = a;
    t = Math.imul(t ^ (t >>> 15), t | 1);
    t ^= t + Math.imul(t ^ (t >>> 7), t | 61);
    return ((t ^ (t >>> 14)) >>> 0) / 4294967296;
  };
}

function hash(text) {
  let h = 2166136261;
  for (let i = 0; i < text.length; i++) h = Math.imul(h ^ text.charCodeAt(i), 16777619);
  return h >>> 0;
}

function iterationRandom() {
  return prng(hash(exec.scenario.name) ^ Math.imul(exec.scenario.iterationInTest + 1, 2654435761));
}

function pointInArea(random) {
  return [AREA.minLon + random() * (AREA.maxLon - AREA.minLon), AREA.minLat + random() * (AREA.maxLat - AREA.minLat)];
}

// The box a 1580 x 1020 px desktop map shows at a zoom (docs/perf/gateway-rate-limits.md's viewport).
function viewportAt(lon, lat, zoom) {
  const degreesPerPixel = 360 / (256 * Math.pow(2, zoom));
  const halfWidth = (1580 / 2) * degreesPerPixel;
  const halfHeight = (1020 / 2) * degreesPerPixel * Math.cos(lat * Math.PI / 180);
  return { minLon: lon - halfWidth, minLat: lat - halfHeight, maxLon: lon + halfWidth, maxLat: lat + halfHeight };
}

function fixed(value) {
  return value.toFixed(6);
}

function tileOf(lon, lat, zoom) {
  const n = Math.pow(2, zoom);
  const x = Math.floor(((lon + 180) / 360) * n);
  const latRad = lat * Math.PI / 180;
  const y = Math.floor(((1 - Math.log(Math.tan(latRad) + 1 / Math.cos(latRad)) / Math.PI) / 2) * n);
  return { x, y };
}

function tile(data, cls) {
  const random = iterationRandom();
  const zoom = data.zooms[Math.floor(random() * data.zooms.length)];
  const [lon, lat] = pointInArea(random);
  const { x, y } = tileOf(lon, lat, zoom);
  const path = data.template.replace('{z}', zoom).replace('{x}', x).replace('{y}', y);
  const res = http.get(`${GATEWAY_URL}${path}`, {
    headers: headers({ 'Accept-Encoding': 'gzip' }),
    tags: { name: 'coelba tile' },
  });
  check(res, { [`${cls}: 200 or 204 (empty tile)`]: r => r.status === 200 || r.status === 204 });
}

export function tiles(data) {
  tile(data, 'tiles');
}

export function tiles_envelope(data) {
  tile(data, 'tiles_envelope');
}

export function byid() {
  const random = iterationRandom();
  const id = POLE_IDS[Math.floor(random() * POLE_IDS.length)];
  const path = CALLER === 'service'
    ? `/api/geoassets/organizations/${SILO_ORGANIZATION_ID}/features/${encodeURIComponent(id)}`
    : `/api/geoassets/features/${encodeURIComponent(id)}`;
  const res = http.get(`${GATEWAY_URL}${path}`, { headers: headers(SILO), tags: { name: 'coelba feature by id' } });
  check(res, {
    'byid: 200': r => r.status === 200,
    'byid: the pole': r => r.status === 200 && r.json('id') === id,
  });
}

export function style() {
  const path = `/silos/${SILO_DOMAIN}/tiles/style.json`;
  const res = http.get(`${GATEWAY_URL}${path}`, { headers: headers(), tags: { name: 'coelba style.json' } });
  check(res, { 'style: 200': r => r.status === 200 && r.json('version') === 8 });
}

// What the map's silo entry reads when it connects (RestAssetProvider, XD01-484/494), one of them per iteration.
const METADATA_PATHS = ['asset-types', 'layers', 'layer-rules', 'features/write-access'];

export function metadata() {
  const random = iterationRandom();
  const path = `/api/geoassets/${METADATA_PATHS[Math.floor(random() * METADATA_PATHS.length)]}`;
  const res = http.get(`${GATEWAY_URL}${path}`, { headers: headers(SILO), tags: { name: 'coelba entry metadata' } });
  check(res, { 'metadata: 200': r => r.status === 200 });
}

export function bounds() {
  const random = iterationRandom();
  const zoom = 15 + Math.floor(random() * 3);
  const [lon, lat] = pointInArea(random);
  const box = viewportAt(lon, lat, zoom);
  const url = `${GATEWAY_URL}/api/geoassets/features/bounds?minLon=${fixed(box.minLon)}&minLat=${fixed(box.minLat)}`
    + `&maxLon=${fixed(box.maxLon)}&maxLat=${fixed(box.maxLat)}&zoom=${zoom}`;
  const res = http.get(url, { headers: headers(SILO), tags: { name: 'coelba features/bounds' } });
  check(res, { 'bounds: 200': r => r.status === 200 && Array.isArray(r.json()) });
}

export function wfs() {
  const random = iterationRandom();
  const [lon, lat] = pointInArea(random);
  const box = viewportAt(lon, lat, 15);
  const url = `${GATEWAY_URL}/wfs?SERVICE=WFS&VERSION=2.0.0&REQUEST=GetFeature&TYPENAMES=geoassets:feature:${POLE_TYPE}`
    + `&COUNT=500&BBOX=${fixed(box.minLon)},${fixed(box.minLat)},${fixed(box.maxLon)},${fixed(box.maxLat)}`;
  const res = http.get(url, { headers: headers(SILO), tags: { name: 'coelba wfs GetFeature' } });
  check(res, { 'wfs: a FeatureCollection': r => r.status === 200 && r.json('type') === 'FeatureCollection' });
}
