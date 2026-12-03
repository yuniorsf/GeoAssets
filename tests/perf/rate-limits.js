// XD01-534: the gateway's rate limiting (XD01-393, XD01-398) against the running test stack, as a deterministic k6 run —
// one virtual user, one iteration, every request in order. tests/e2e/suites/perf.sh recreates the gateway first with small
// buckets that never refill during the run (PERF_RATE_LIMIT_API_TOKENS / _TILE_TOKENS tokens, one more every
// PERF_RATE_LIMIT_PERIOD_SECONDS), so exactly N requests of a caller pass and the next one is refused. It also trusts this
// container's address as a proxy (its X-Forwarded-For names another client) and tolerates 1 s of token clock skew.
//
// What it proves (docs/perf/gateway-rate-limits.md):
//   * a caller over its bucket gets 429 + Retry-After + application/problem+json {code: rate-limit.exceeded, policy};
//   * the bucket of a validated token is its organization's (org_id): two CEMAR users share one, COELBA has its own;
//   * without an organization claim, its subject's (oid): two such users don't share;
//   * a forged token (bad signature, whatever it claims) and an expired one key by the client address — they share that
//     address's bucket with each other and with anonymous requests, and another (trusted-forwarded) address has its own;
//   * the tiles bucket (/tiles, /silos, /wms, /wfs) and the API bucket (everything else) are independent, both ways.
// Every check must pass (thresholds: checks rate == 1, no 5xx / transport error): k6 exits 99 otherwise.
import http from 'k6/http';
import { check, group, sleep, fail } from 'k6';
import { Counter } from 'k6/metrics';
import { GATEWAY_URL, ORG, bearer, envInt, forgedToken, jwtPart, userToken } from './lib/stack.js';

const API_TOKENS = envInt('PERF_RATE_LIMIT_API_TOKENS', 12);
const TILE_TOKENS = envInt('PERF_RATE_LIMIT_TILE_TOKENS', 8);
const PERIOD_SECONDS = envInt('PERF_RATE_LIMIT_PERIOD_SECONDS', 300);
const CLOCK_SKEW_SECONDS = envInt('PERF_GATEWAY_CLOCK_SKEW_SECONDS', 1);
const FORWARDED_CLIENT = __ENV.PERF_FORWARDED_CLIENT_IP || '198.51.100.7';
const SHORT_LIVED_CLIENT = { id: 'geoassets-e2e-short-lived', secret: 'geoassets-e2e-short-lived-secret' };

const rejected = new Counter('rate_limited_responses');

export const options = {
  scenarios: {
    rate_limits: { executor: 'per-vu-iterations', vus: 1, iterations: 1, maxDuration: '3m' },
  },
  thresholds: {
    checks: ['rate==1'],
    // 401/403 are the backends' answers to the probes' tokens and 429 the point of the test; anything else is a failure.
    http_req_failed: ['rate==0'],
    'rate_limited_responses{policy:api}': ['count>0'],
    'rate_limited_responses{policy:tiles}': ['count>0'],
  },
  setupTimeout: '2m',
};

http.setResponseCallback(http.expectedStatuses(200, 401, 403, 429));

export function setup() {
  const usernames = ['cemar-operator', 'cemar-viewer', 'coelba-operator', 'kernel-admin', 'unauthorized-caller', 'cemar-partner'];
  const tokens = {};
  for (const username of usernames) tokens[username] = userToken(username);
  const orgOf = username => jwtPart(tokens[username], 1).org_id || null;
  if (orgOf('cemar-operator') !== ORG.cemar || orgOf('cemar-viewer') !== ORG.cemar || orgOf('coelba-operator') !== ORG.coelba
      || orgOf('kernel-admin') !== null || orgOf('unauthorized-caller') !== null) {
    fail('the personas no longer carry the organization claims this test relies on (deploy/test/idp/users.json)');
  }
  return { tokens };
}

function api(token, headers) {
  return http.get(`${GATEWAY_URL}/api/identity/me`, { headers: Object.assign(bearer(token), headers || {}), tags: { probe: 'api' } });
}

function tiles(token, headers) {
  return http.get(`${GATEWAY_URL}/tiles/style.json`, { headers: Object.assign(bearer(token), headers || {}), tags: { probe: 'tiles' } });
}

/** Sends `count` requests (`send(i)`) that all fit in the caller's bucket: none may be 429. Returns their statuses. */
function spend(label, count, send, expectedStatus) {
  const statuses = [];
  for (let i = 0; i < count; i++) statuses.push(send(i).status);
  const checks = {};
  checks[`${label}: all ${count} requests within the bucket pass the limiter`] = s => s.every(x => x !== 429);
  if (expectedStatus) checks[`${label}: the backend answers ${expectedStatus}`] = s => s.every(x => x === expectedStatus);
  check(statuses, checks);
  return statuses;
}

/** The answer of a request over its bucket: 429, Retry-After, the problem body of GatewayRateLimiting.RejectAsync. */
function expectRejected(label, res, policy) {
  if (res.status === 429) rejected.add(1, { policy });
  let body = null;
  try { body = res.json(); } catch (_) { body = null; }
  const retryAfter = Number(res.headers['Retry-After']);
  check(res, {
    [`${label}: 429`]: r => r.status === 429,
    [`${label}: Retry-After is whole seconds in [1, ${PERIOD_SECONDS}]`]:
      () => Number.isInteger(retryAfter) && retryAfter >= 1 && retryAfter <= PERIOD_SECONDS,
    [`${label}: application/problem+json`]: r => String(r.headers['Content-Type'] || '').startsWith('application/problem+json'),
    [`${label}: code rate-limit.exceeded`]: () => body !== null && body.code === 'rate-limit.exceeded',
    [`${label}: policy ${policy}`]: () => body !== null && body.policy === policy && body.status === 429,
  });
}

function expectPassed(label, res, expectedStatus) {
  check(res, {
    [`${label}: passes the limiter`]: r => r.status !== 429,
    ...(expectedStatus ? { [`${label}: the backend answers ${expectedStatus}`]: r => r.status === expectedStatus } : {}),
  });
}

export default function (data) {
  const t = data.tokens;

  group('organization buckets', () => {
    spend('CEMAR operator, api', API_TOKENS, () => api(t['cemar-operator']), 200);
    expectRejected('CEMAR operator over the api bucket', api(t['cemar-operator']), 'api');
    // Another CEMAR user: the bucket is the organization's, not the user's.
    expectRejected('CEMAR viewer (same organization) shares the exhausted bucket', api(t['cemar-viewer']), 'api');
    // COELBA: a bucket of its own, whole.
    spend('COELBA operator, api', API_TOKENS, () => api(t['coelba-operator']), 200);
    expectRejected('COELBA operator over its own api bucket', api(t['coelba-operator']), 'api');
  });

  group('tiles and api buckets are independent', () => {
    // CEMAR's api bucket is empty; its tiles bucket is whole.
    spend('CEMAR operator, tiles after its api bucket ran out', TILE_TOKENS, () => tiles(t['cemar-operator']), 200);
    expectRejected('CEMAR operator over the tiles bucket', tiles(t['cemar-operator']), 'tiles');
    // The other way round: the partner organization runs out of tiles first and keeps its api bucket.
    spend('CEMAR partner, tiles', TILE_TOKENS, () => tiles(t['cemar-partner']));
    expectRejected('CEMAR partner over the tiles bucket', tiles(t['cemar-partner']), 'tiles');
    expectPassed('CEMAR partner, api after its tiles bucket ran out', api(t['cemar-partner']), 200);
  });

  group('subject buckets (no organization claim)', () => {
    spend('kernel admin (oid, no org_id), api', API_TOKENS, () => api(t['kernel-admin']), 200);
    expectRejected('kernel admin over its api bucket', api(t['kernel-admin']), 'api');
    // Another subject without an organization: its own bucket.
    expectPassed('unauthorized caller (another oid, no org_id) is not in the admin\'s bucket', api(t['unauthorized-caller']));
  });

  group('forged and expired tokens key by the client address', () => {
    // A validly signed token that expires in 5 s (deploy/test/idp/clients.json), first used while valid: its own
    // organization's bucket (NeutralOperator's, untouched so far).
    const shortLived = userToken('neutral-operator-reviewer', SHORT_LIVED_CLIENT);
    const claims = jwtPart(shortLived, 1);
    expectPassed('short-lived token while valid (its organization\'s bucket)', api(shortLived), 200);

    // Forged tokens, each naming a different subject and organization: were their claims believed, each would have a
    // bucket of its own and none would be refused. They all land in this container's address bucket.
    const real = t['cemar-operator'];
    const forged = i => forgedToken(real, Object.assign({}, jwtPart(real, 1), {
      oid: `f0000000-0000-4000-8000-${String(i).padStart(12, '0')}`,
      sub: `f0000000-0000-4000-8000-${String(i).padStart(12, '0')}`,
      org_id: `f1000000-0000-4000-8000-${String(i).padStart(12, '0')}`,
    }));
    spend('forged tokens (distinct subjects/organizations), api', API_TOKENS, i => api(forged(i)), 401);
    expectRejected('one more forged token: the address bucket is exhausted', api(forged(API_TOKENS)), 'api');
    expectRejected('a request without a token shares the address bucket', api(null), 'api');

    // The short-lived token, now expired (past the gateway's clock skew): the same address bucket.
    const waitSeconds = claims.exp + CLOCK_SKEW_SECONDS + 2 - Date.now() / 1000;
    if (waitSeconds > 0) sleep(waitSeconds);
    expectRejected('the expired (validly signed) token shares the address bucket', api(shortLived), 'api');

    // Valid tokens from the same address keep their own buckets; another client address (X-Forwarded-For from a trusted
    // proxy) has a bucket of its own; and the address's tiles bucket is separate from its api bucket.
    expectPassed('a valid token from the same address keeps its organization\'s bucket', api(t['cemar-partner']), 200);
    expectPassed('a forged token from another client address (trusted X-Forwarded-For)',
      api(forged(API_TOKENS + 1), { 'X-Forwarded-For': FORWARDED_CLIENT }), 401);
    expectPassed('a forged token on tiles: the address\'s tiles bucket is separate', tiles(forged(API_TOKENS + 2)), 401);
  });
}
