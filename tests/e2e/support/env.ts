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

/** Where the setup project keeps each persona's signed-in browser state (under TestResults/, git-ignored). */
export const authDir = path.join(artifactsDir, 'playwright-auth');

/** The kernel's REST API through the gateway — what a REST pool entry names (Api:BaseUrl of the web settings). */
export const kernelApiUrl = `${gatewayUrl}/api/geoassets`;
