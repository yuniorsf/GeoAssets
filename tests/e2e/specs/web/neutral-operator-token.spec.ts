import { signInWithSavedSession } from '../../support/auth';
import { kernelScope, neutralOperatorScope } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { apiAudiencesOf, audiences, bearerClaims } from '../../support/jwt';
import type { Exchange } from '../../support/network';
import { personas } from '../../support/personas';
import { pollUntil } from '../../support/wait';

/**
 * XD01-569 — the Web client's calls to NeutralOperator carry a NeutralOperator token on a standards-compliant OIDC
 * provider, not only on Entra. NeutralOperator's API is another resource than the kernel's (GeoAssetsServer:RouteScopes,
 * `/api/v/neutral-operator/`), so its token is requested on its own; sign-in asks consent for its scope (MSAL.js'
 * `extraScopesToConsent`), so the grant covers it. Before, the sign-in named the kernel's scope only and the token for
 * NeutralOperator came from a refresh-token exchange that only Entra's multi-resource refresh tokens answer: this stack's IdP
 * answered it with a kernel token, and every NeutralOperator call was 401.
 *
 * Signed in (no reload: the sign-in redirect's callback), the client loads the order types from every root —
 * NeutralOperator's among them — and the service-order page lists orders from them: each NeutralOperator call answers 200,
 * with a token whose `aud` names NeutralOperator's API, and the kernel's calls with one whose `aud` names the kernel's. (On
 * Entra each is a token of its own API; this IdP issues one token for the whole grant, its `aud` naming both APIs.)
 */
test.use({ persona: personas.kernelAdmin });

const neutralOperatorCalls = /^\/api\/v\/neutral-operator\//;
const orderTypes = /^\/api\/v\/neutral-operator\/workflow\/order-types$/;
const kernelCalls = /^\/api\/(geoassets|workflow|registry|identity)\//;

function describe(exchanges: readonly Exchange[]): string {
  return exchanges.map(e => `${new URL(e.url).pathname} ${e.status} aud=${JSON.stringify(audiences(bearerClaims(e.authorization)))}`).join('; ');
}

function expectAudience(exchanges: readonly Exchange[], scope: string, what: string): void {
  const expected = apiAudiencesOf(scope);
  for (const exchange of exchanges) {
    const aud = audiences(bearerClaims(exchange.authorization));
    expect(aud.some(a => expected.includes(a)), `${what}: ${new URL(exchange.url).pathname} carries a token for ${scope} (aud ${JSON.stringify(aud)})`).toBe(true);
  }
}

test('a signed-in persona\'s NeutralOperator calls carry a NeutralOperator token and succeed', async ({ page, persona, gateway }) => {
  const signIn = gateway.mark();
  await signInWithSavedSession(page, persona);

  // Signed in: the order types are loaded from NeutralOperator too (OrderTypeCatalogLoader.LoadOnSignIn).
  const loaded = await pollUntil('the signed-in client asks NeutralOperator for its order types',
    async () => gateway.since(signIn, orderTypes), exchanges => exchanges.length > 0);
  console.log(`NeutralOperator after sign-in: ${describe(loaded)}`);
  expectAudience(loaded, neutralOperatorScope, 'the order types');
  expect(loaded.map(e => e.status), `NeutralOperator answers its order types (${describe(loaded)})`).toEqual(loaded.map(() => 200));

  // The service-order page: its order list asks every root, NeutralOperator's included.
  const opened = gateway.mark();
  await page.evaluate(() => (window as unknown as { Blazor: { navigateTo(uri: string): void } }).Blazor.navigateTo('/service-orders'));
  await page.waitForURL(url => url.pathname === '/service-orders');
  await expect(page.locator('.order-types-unavailable'), 'the order types loaded: no notice').toBeHidden();
  const listed = await pollUntil('the service-order page asks NeutralOperator',
    async () => gateway.since(opened, neutralOperatorCalls), exchanges => exchanges.length > 0);

  const calls = gateway.since(signIn, neutralOperatorCalls);
  console.log(`NeutralOperator calls: ${describe(calls)}`);
  expect(listed.length).toBeGreaterThan(0);
  expectAudience(calls, neutralOperatorScope, 'NeutralOperator');
  expect(calls.filter(e => e.status >= 400), `no NeutralOperator call fails (${describe(calls)})`).toEqual([]);

  const kernel = gateway.since(signIn, kernelCalls).filter(e => e.authorization);
  expect(kernel.length, 'the kernel was called with a token too').toBeGreaterThan(0);
  expectAudience(kernel, kernelScope, 'the kernel');
});
