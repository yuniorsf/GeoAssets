// XD01-534: what the k6 scripts know about the isolated test stack (deploy/test/README.md) — its gateway, its identity
// provider (password grant, as the E2E suites) and the personas. tests/e2e/suites/perf.sh runs k6 inside the stack's
// network, so the defaults are the in-network addresses; every value can be overridden through the environment.
import http from 'k6/http';
import encoding from 'k6/encoding';
import { fail } from 'k6';

export const GATEWAY_URL = (__ENV.PERF_GATEWAY_URL || 'http://gateway:8080').replace(/\/$/, '');
export const TOKEN_ENDPOINT = __ENV.PERF_TOKEN_ENDPOINT
  || 'https://idp:8443/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token';
export const KERNEL_SCOPE = __ENV.PERF_KERNEL_SCOPE || 'api://11111111-0000-4000-8000-000000000526/access_as_user';
const CLIENT_ID = __ENV.PERF_CLIENT_ID || 'geoassets-e2e';
const CLIENT_SECRET = __ENV.PERF_CLIENT_SECRET || 'geoassets-e2e-secret';
const PASSWORD = __ENV.PERF_PASSWORD || 'E2e-Passw0rd!';

// The persona organizations (org_id) of deploy/test/idp/users.json.
export const ORG = {
  cemar: 'c0000000-0000-4000-8000-000000000526',
  coelba: 'c1000000-0000-4000-8000-000000000526',
  neutralOperator: 'c2000000-0000-4000-8000-000000000526',
  cemarPartner: 'c4000000-0000-4000-8000-000000000532',
};

export function envInt(name, fallback) {
  const raw = __ENV[name];
  if (raw === undefined || raw === '') return fallback;
  const value = Number(raw);
  if (!Number.isInteger(value)) fail(`${name} must be a whole number (got '${raw}')`);
  return value;
}

export function envNumber(name, fallback) {
  const raw = __ENV[name];
  if (raw === undefined || raw === '') return fallback;
  const value = Number(raw);
  if (!Number.isFinite(value)) fail(`${name} must be a number (got '${raw}')`);
  return value;
}

/** A persona's access token for the kernel API, from the password grant (optionally of another client). */
export function userToken(username, client) {
  const res = http.post(TOKEN_ENDPOINT, {
    grant_type: 'password',
    client_id: (client && client.id) || CLIENT_ID,
    client_secret: (client && client.secret) || CLIENT_SECRET,
    username,
    password: PASSWORD,
    scope: KERNEL_SCOPE,
  }, { tags: { endpoint: 'token' }, responseCallback: http.expectedStatuses(200) });
  if (res.status !== 200 || !res.json('access_token')) {
    fail(`no token for ${username} from ${TOKEN_ENDPOINT}: ${res.status} ${String(res.body).slice(0, 200)}`);
  }
  return res.json('access_token');
}

/** The JSON of a JWT's header or payload segment (0 or 1). */
export function jwtPart(token, index) {
  return JSON.parse(encoding.b64decode(token.split('.')[index], 'rawurl', 's'));
}

/**
 * A token the gateway must refuse to trust (XD01-398): the real header (alg and kid of the IdP's signing key, so no key
 * refetch is triggered), the given claims, and a signature that is not one.
 */
export function forgedToken(realToken, claims) {
  const header = realToken.split('.')[0];
  const payload = encoding.b64encode(JSON.stringify(claims), 'rawurl');
  const signature = encoding.b64encode(`forged-by-xd01-534-${claims.oid}`, 'rawurl');
  return `${header}.${payload}.${signature}`;
}

export function bearer(token) {
  return token ? { Authorization: `Bearer ${token}` } : {};
}
