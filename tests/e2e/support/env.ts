import path from 'node:path';
import { fileURLToPath } from 'node:url';

/**
 * The isolated Compose test stack (deploy/docker-compose.test.yaml) as scripts/test-e2e.sh exports it — the defaults are
 * the stack's fixed ports, so `npx playwright test` also runs against a stack started with `--keep`.
 */
const here = path.dirname(fileURLToPath(import.meta.url));
export const repoRoot = path.resolve(here, '..', '..', '..');

const env = (name: string, fallback: string) => process.env[name]?.trim() || fallback;

export const webUrl = env('E2E_WEB_URL', 'http://localhost:18081');
export const gatewayUrl = env('E2E_GATEWAY_URL', 'http://localhost:18090');
export const idpUrl = env('E2E_IDP_URL', 'https://localhost:18085');
export const password = env('E2E_PASSWORD', 'E2e-Passw0rd!');
export const composeProject = env('E2E_COMPOSE_PROJECT', 'geoassets-test');
export const composeFile = env('E2E_COMPOSE_FILE', path.join(repoRoot, 'deploy', 'docker-compose.test.yaml'));
export const artifactsDir = env('E2E_ARTIFACTS_DIR', path.join(repoRoot, 'TestResults', 'e2e'));

/**
 * XD01-691: the web client's render mode (`scripts/test-e2e.sh --map-render-mode`, the web service's
 * GEOASSETS_MAP_RENDER_MODE): MapLibre runs specs/web/, Leaflet and Canvas run specs/web-leaflet/ (playwright.config.ts).
 */
export const mapRenderMode = ((): 'MapLibre' | 'Leaflet' | 'Canvas' => {
  const value = env('E2E_MAP_RENDER_MODE', 'MapLibre');
  if (value !== 'MapLibre' && value !== 'Leaflet' && value !== 'Canvas') {
    throw new Error(`E2E_MAP_RENDER_MODE must be MapLibre, Leaflet or Canvas, not '${value}'`);
  }
  return value;
})();

/** The kernel's and NeutralOperator's API scopes (deploy/test/idp; the web settings' GeoAssetsServer:ApiScope and RouteScopes). */
export const kernelScope = env('E2E_KERNEL_SCOPE', 'api://11111111-0000-4000-8000-000000000526/access_as_user');
export const neutralOperatorScope = env('E2E_NEUTRAL_OPERATOR_SCOPE', 'api://22222222-0000-4000-8000-000000000526/access_as_user');

/** Whether the suite runs in CI (`CI` set to anything but `false`/`0`): a slower, shared runner gets longer waits. */
export const isCi = !!process.env.CI && !/^(false|0)$/i.test(process.env.CI.trim());

/** A positive whole number of milliseconds from the environment, else the fallback; anything else fails the run at once. */
const milliseconds = (name: string, fallback: number): number => {
  const raw = process.env[name]?.trim();
  if (!raw) return fallback;
  const value = Number(raw);
  if (!Number.isInteger(value) || value <= 0) throw new Error(`${name} must be a positive whole number of milliseconds, not '${raw}'`);
  return value;
};

/**
 * XD01-570: how long a map or tile expectation may take — the map idle, a feature drawn from a tile set or the overlay,
 * a style or tile request answered, the selection or context menu a map click opens (support/wait.ts, support/map.ts).
 * Under host load the MapLibre map (SwiftShader WebGL, the WebAssembly client's interop) and the tile hosts take far longer
 * than an idle machine's few seconds, so the default is generous here and longer in CI (`E2E_MAP_TIMEOUT_MS` overrides).
 */
export const mapTimeoutMs = milliseconds('E2E_MAP_TIMEOUT_MS', isCi ? 180_000 : 90_000);

/** Playwright's default for every other expectation (plain UI state): its own 30 s here, longer in CI. */
export const expectTimeoutMs = isCi ? 60_000 : 30_000;

/**
 * One test's budget (`E2E_TEST_TIMEOUT_MS` overrides): a web spec signs in, connects its entry and waits for the map a few
 * times in a row (up to five map waits on its longest path), so it is derived from the map timeout to never cut those short.
 */
export const testTimeoutMs = milliseconds('E2E_TEST_TIMEOUT_MS', Math.max(180_000, 5 * mapTimeoutMs));

/** Where the setup project keeps each persona's signed-in browser state (under TestResults/, git-ignored). */
export const authDir = path.join(artifactsDir, 'playwright-auth');

/** The kernel's REST API through the gateway — what a REST pool entry names (Api:BaseUrl of the web settings). */
export const kernelApiUrl = `${gatewayUrl}/api/geoassets`;
