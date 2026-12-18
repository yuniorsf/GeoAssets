import { kernelApiUrl, kernelScope, password } from './env';
import type { Persona } from './personas';

/**
 * XD01-691 — the kernel's REST API as a persona, outside the browser: the password grant of the stack's IdP (the
 * non-interactive path deploy/test/smoke/smoke.sh and k6 use; the IdP's TLS certificate trusted through
 * NODE_EXTRA_CA_CERTS, which scripts/test-e2e.sh sets). For specs that need features the seed doesn't hold.
 */
const tokenEndpoint = process.env.E2E_TOKEN_ENDPOINT?.trim()
  || 'https://localhost:18085/e2e00000-0000-4000-8000-000000000531/oauth2/v2.0/token';
const clientId = process.env.E2E_CLIENT_ID?.trim() || 'geoassets-e2e';
const clientSecret = process.env.E2E_CLIENT_SECRET?.trim() || 'geoassets-e2e-secret';

/** A persona's access token for the kernel's API. */
export async function kernelToken(persona: Persona): Promise<string> {
  const response = await fetch(tokenEndpoint, {
    method: 'POST',
    headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({
      grant_type: 'password', client_id: clientId, client_secret: clientSecret,
      username: persona.username, password, scope: kernelScope,
    }),
  });
  if (!response.ok) throw new Error(`token for ${persona.username}: ${response.status} ${await response.text()}`);
  return ((await response.json()) as { access_token: string }).access_token;
}

export interface NewFeature {
  readonly id: string;
  readonly name: string;
  readonly assetTypeId: string;
  readonly geometry: { readonly type: 'Point' | 'LineString' | 'Polygon'; readonly coordinates: unknown };
}

/** Creates a feature of the shared catalog through the gateway (`POST /api/geoassets/features`). */
export async function createFeature(token: string, feature: NewFeature): Promise<void> {
  const response = await fetch(`${kernelApiUrl}/features`, {
    method: 'POST',
    headers: { Authorization: `Bearer ${token}`, 'Content-Type': 'application/json' },
    body: JSON.stringify({
      type: 'Feature', id: feature.id, geometry: feature.geometry,
      properties: { name: feature.name, assetTypeId: feature.assetTypeId }, topology: [],
    }),
  });
  if (response.status !== 201) throw new Error(`create ${feature.id}: ${response.status} ${await response.text()}`);
}

/** Deletes a feature (a 404 — already gone — is fine). */
export async function deleteFeature(token: string, id: string): Promise<void> {
  const response = await fetch(`${kernelApiUrl}/features/${encodeURIComponent(id)}`, {
    method: 'DELETE',
    headers: { Authorization: `Bearer ${token}` },
  });
  if (response.status !== 204 && response.status !== 404) throw new Error(`delete ${id}: ${response.status} ${await response.text()}`);
}
