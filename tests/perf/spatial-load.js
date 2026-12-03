// XD01-534: a PostGIS spatial load profile through the gateway, against the perf grid that tests/e2e/suites/perf.sh seeds
// (deploy/test/db/seed/perf-grid.sql: COELBA poles and wires in the kernel and in the COELBA silo), as the COELBA
// operator. Per target — the kernel (no tenant header, /tiles/…) and the COELBA silo (X-Tenant-Domain: coelba.local,
// /silos/coelba.local/tiles/…) — three open-model request classes at a constant arrival rate, the map's reads:
//   bounds  GET /api/geoassets/features/bounds  a desktop map viewport (1580 x 1020 px) at zoom 15-17, with its zoom
//           (GetInViewportAsync: ST_Intersects + LIMIT in PostGIS)
//   tiles   GET <style.json's vector tile URL>  a tile at zoom 12-16 (ST_AsMVT on a cache miss; the kernel's tile cache
//           keeps it afterwards, as in production — repeats in the run are cache hits)
//   wfs     GET /wfs?REQUEST=GetFeature&BBOX=…  a zoom-15 viewport of poles, COUNT=500 (GetPageAsync: ST_Intersects +
//           LIMIT/OFFSET and the bounded count)
// Every request's box or tile is drawn from a seeded PRNG of its iteration, so two runs send the same sequence.
// A warm-up (PERF_WARMUP, default 15s, tagged phase:warmup) precedes the measured window (PERF_DURATION, default 60s,
// phase:measure); the thresholds read the measured window only. Budgets: docs/perf/spatial-load-budgets.md.
import http from 'k6/http';
import exec from 'k6/execution';
import { check, fail } from 'k6';
import { GATEWAY_URL, bearer, envInt, envNumber, userToken } from './lib/stack.js';

const SILO_DOMAIN = __ENV.PERF_SILO_DOMAIN || 'coelba.local';
const TARGETS = (__ENV.PERF_TARGETS || 'kernel,silo').split(',').map(s => s.trim()).filter(Boolean);
const CLASSES = ['bounds', 'tiles', 'wfs'];
const DURATION = __ENV.PERF_DURATION || '60s';
const WARMUP = __ENV.PERF_WARMUP || '15s';

// The grid of perf-grid.sql (its psql variables perf_columns / perf_rows, spacing 0.002 deg from (-41.2, -12.6)).
const GRID = {
  minLon: -41.2,
  minLat: -12.6,
  step: 0.002,
  columns: envInt('PERF_GRID_COLUMNS', 200),
  rows: envInt('PERF_GRID_ROWS', 100),
};
GRID.maxLon = GRID.minLon + (GRID.columns - 1) * GRID.step;
GRID.maxLat = GRID.minLat + (GRID.rows - 1) * GRID.step;

const POLE_TYPE = '00000000-0000-0000-0000-000000000004';

// Requests per second, per target, in the measured window (the warm-up runs at a fifth of them, at least 1/s).
const RATES = {
  bounds: envNumber('PERF_RATE_BOUNDS', 5),
  tiles: envNumber('PERF_RATE_TILES', 30),
  wfs: envNumber('PERF_RATE_WFS', 3),
};

// Latency budgets (ms) of the measured window, per request class, the same for both targets — measured on the reference
// machine with headroom (docs/perf/spatial-load-budgets.md); a CI runner sets its own through the environment.
const BUDGETS = {
  bounds: { p95: envNumber('PERF_BUDGET_BOUNDS_P95_MS', 75), p99: envNumber('PERF_BUDGET_BOUNDS_P99_MS', 250) },
  tiles: { p95: envNumber('PERF_BUDGET_TILES_P95_MS', 50), p99: envNumber('PERF_BUDGET_TILES_P99_MS', 200) },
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
    [`checks{phase:measure}`]: [`rate>${1 - MAX_ERROR_RATE}`],
  };
  let planned = 0;
  for (const target of TARGETS) {
    if (target !== 'kernel' && target !== 'silo') fail(`PERF_TARGETS takes kernel and/or silo (got '${target}')`);
    for (const cls of CLASSES) {
      const rate = RATES[cls];
      if (!(rate > 0)) continue;
      // Concurrency cap: two seconds' worth of requests in flight — beyond it the run drops iterations (a failure).
      const maxVUs = Math.max(8, Math.ceil(rate * 2));
      scenarios[`${target}_${cls}_warmup`] = {
        executor: 'constant-arrival-rate', exec: cls, rate: Math.max(1, Math.round(rate / 5)), timeUnit: '1s',
        duration: WARMUP, preAllocatedVUs: 2, maxVUs, tags: { target, endpoint: cls, phase: 'warmup' },
      };
      scenarios[`${target}_${cls}_measure`] = {
        executor: 'constant-arrival-rate', exec: cls, rate, timeUnit: '1s', duration: DURATION, startTime: WARMUP,
        preAllocatedVUs: Math.max(2, Math.ceil(rate / 2)), maxVUs, tags: { target, endpoint: cls, phase: 'measure' },
      };
      planned += rate * seconds(DURATION);
      const filter = `target:${target},endpoint:${cls},phase:measure`;
      thresholds[`http_req_duration{${filter}}`] = [`p(95)<${BUDGETS[cls].p95}`, `p(99)<${BUDGETS[cls].p99}`];
      thresholds[`http_req_failed{${filter}}`] = [`rate<${MAX_ERROR_RATE}`];
    }
  }
  // Iterations the arrival rate could not start (every VU busy): the system fell behind the offered load.
  thresholds.dropped_iterations = [`count<=${Math.floor(planned * MAX_ERROR_RATE)}`];
  return {
    scenarios,
    thresholds,
    setupTimeout: '2m',
    summaryTrendStats: ['avg', 'min', 'med', 'p(90)', 'p(95)', 'p(99)', 'max'],
    discardResponseBodies: false,
  };
}

export const options = buildOptions();

http.setResponseCallback(http.expectedStatuses(200, 204));

function siloHeaders(target) {
  return target === 'silo' ? { 'X-Tenant-Domain': SILO_DOMAIN } : {};
}

/** The style's first vector source's tile URL template, as a gateway path, and its zoom range. */
function vectorSource(token, target) {
  const path = target === 'silo' ? `/silos/${SILO_DOMAIN}/tiles/style.json` : '/tiles/style.json';
  const res = http.get(`${GATEWAY_URL}${path}`, { headers: bearer(token), tags: { phase: 'setup' } });
  if (res.status !== 200) fail(`${target} ${path}: ${res.status} ${String(res.body).slice(0, 200)}`);
  const style = res.json();
  const sources = Object.keys(style.sources || {})
    .map(id => Object.assign({ id }, style.sources[id]))
    .filter(s => s.type === 'vector' && Array.isArray(s.tiles) && s.tiles.length > 0);
  if (sources.length === 0) fail(`${target} ${path} has no vector source: ${String(res.body).slice(0, 300)}`);
  const source = sources[0];
  // The style's URLs are absolute (the host as the backend saw it); the path is what goes through the gateway.
  const template = source.tiles[0].replace(/^https?:\/\/[^/]+/, '');
  return { id: source.id, template, minzoom: source.minzoom || 0, maxzoom: source.maxzoom === undefined ? 22 : source.maxzoom };
}

export function setup() {
  const token = userToken(__ENV.PERF_USERNAME || 'coelba-operator');
  const targets = {};
  for (const target of TARGETS) {
    const source = vectorSource(token, target);
    const zooms = [12, 13, 14, 15, 16].filter(z => z >= source.minzoom && z <= source.maxzoom);
    if (zooms.length === 0) fail(`${target}: the vector source ${source.id} has no zoom in 12-16 (${source.minzoom}-${source.maxzoom})`);
    // The grid must be there: a viewport in its middle holds poles.
    const probe = http.get(boundsUrl(viewportAt((GRID.minLon + GRID.maxLon) / 2, (GRID.minLat + GRID.maxLat) / 2, 15), 15),
      { headers: Object.assign(bearer(token), siloHeaders(target)), tags: { phase: 'setup' } });
    const found = probe.status === 200 ? probe.json().length : -1;
    if (!(found > 0)) {
      fail(`${target}: no perf-grid feature in the middle of the grid (${probe.status}) — was deploy/test/db/seed/perf-grid.sql applied?`);
    }
    targets[target] = { template: source.template, zooms };
  }
  return { token, targets };
}

// mulberry32: a small, well-mixed PRNG; one stream per (scenario, iteration), so the run is reproducible.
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

function targetOf() {
  return exec.scenario.name.split('_')[0];
}

function pointInGrid(random) {
  return [GRID.minLon + random() * (GRID.maxLon - GRID.minLon), GRID.minLat + random() * (GRID.maxLat - GRID.minLat)];
}

// The box a 1580 x 1020 px map (docs/perf/gateway-rate-limits.md's desktop viewport) shows at a zoom, around a point.
function viewportAt(lon, lat, zoom) {
  const degreesPerPixel = 360 / (256 * Math.pow(2, zoom));
  const halfWidth = (1580 / 2) * degreesPerPixel;
  const halfHeight = (1020 / 2) * degreesPerPixel * Math.cos(lat * Math.PI / 180);
  return { minLon: lon - halfWidth, minLat: lat - halfHeight, maxLon: lon + halfWidth, maxLat: lat + halfHeight };
}

function fixed(value) {
  return value.toFixed(6);
}

function boundsUrl(box, zoom) {
  return `${GATEWAY_URL}/api/geoassets/features/bounds?minLon=${fixed(box.minLon)}&minLat=${fixed(box.minLat)}`
    + `&maxLon=${fixed(box.maxLon)}&maxLat=${fixed(box.maxLat)}&zoom=${zoom}`;
}

export function bounds(data) {
  const target = targetOf();
  const random = iterationRandom();
  const zoom = 15 + Math.floor(random() * 3);
  const [lon, lat] = pointInGrid(random);
  const res = http.get(boundsUrl(viewportAt(lon, lat, zoom), zoom),
    { headers: Object.assign(bearer(data.token), siloHeaders(target)), tags: { name: `${target} features/bounds` } });
  check(res, {
    'bounds: 200': r => r.status === 200,
    'bounds: features of the grid': r => r.status === 200 && Array.isArray(r.json()) && r.json().length > 0,
  });
}

function tileOf(lon, lat, zoom) {
  const n = Math.pow(2, zoom);
  const x = Math.floor(((lon + 180) / 360) * n);
  const latRad = lat * Math.PI / 180;
  const y = Math.floor(((1 - Math.log(Math.tan(latRad) + 1 / Math.cos(latRad)) / Math.PI) / 2) * n);
  return { x, y };
}

export function tiles(data) {
  const target = targetOf();
  const random = iterationRandom();
  const { template, zooms } = data.targets[target];
  const zoom = zooms[Math.floor(random() * zooms.length)];
  const [lon, lat] = pointInGrid(random);
  const { x, y } = tileOf(lon, lat, zoom);
  const path = template.replace('{z}', zoom).replace('{x}', x).replace('{y}', y);
  const res = http.get(`${GATEWAY_URL}${path}`, {
    headers: Object.assign(bearer(data.token), { 'Accept-Encoding': 'gzip' }),
    tags: { name: `${target} tile` },
  });
  check(res, { 'tiles: 200 or 204 (empty tile)': r => r.status === 200 || r.status === 204 });
}

export function wfs(data) {
  const target = targetOf();
  const random = iterationRandom();
  const [lon, lat] = pointInGrid(random);
  const box = viewportAt(lon, lat, 15);
  const url = `${GATEWAY_URL}/wfs?SERVICE=WFS&VERSION=2.0.0&REQUEST=GetFeature&TYPENAMES=geoassets:feature:${POLE_TYPE}`
    + `&COUNT=500&BBOX=${fixed(box.minLon)},${fixed(box.minLat)},${fixed(box.maxLon)},${fixed(box.maxLat)}`;
  const res = http.get(url, { headers: Object.assign(bearer(data.token), siloHeaders(target)), tags: { name: `${target} wfs GetFeature` } });
  check(res, {
    'wfs: 200': r => r.status === 200,
    'wfs: a FeatureCollection of the grid': r => {
      if (r.status !== 200) return false;
      const body = r.json();
      return body.type === 'FeatureCollection' && Array.isArray(body.features) && body.features.length > 0;
    },
  });
}
