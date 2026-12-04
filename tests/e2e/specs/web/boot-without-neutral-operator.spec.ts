import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import type { Page } from '@playwright/test';
import { expectSignedIn, signInWithSavedSession } from '../../support/auth';
import { composeFile, composeProject, gatewayUrl, kernelApiUrl, mapTimeoutMs, neutralOperatorScope } from '../../support/env';
import type { NetworkLog } from '../../support/network';
import { expect, test } from '../../support/fixtures';
import { apiAudiencesOf, audiences, bearerClaims } from '../../support/jwt';
import { expectDrawnFrom, jumpTo, waitForMapIdle } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { pollUntil } from '../../support/wait';

/**
 * XD01-568 — one vertical host down never takes the Web client down: with the `neutral-operator` container stopped, a
 * signed-in boot (MSAL's token cache restored from the tab's sessionStorage, so Program.cs loads the order types with a
 * token) gets a failure for NeutralOperator's `/api/v/neutral-operator/workflow/order-types` through the gateway, and
 * still starts: no error banner, the persona in the top bar, the map drawing the kernel's tiles, and a non-fatal notice
 * where service orders are offered (the order list says it could not be loaded instead of failing the page). Started
 * again, NeutralOperator is asked for its order types on demand — when the service-order page opens, and from the notice's
 * retry — and once it answers them (200, to the restored session's token for its own API: sign-in asked consent for its
 * scope, XD01-569) the notice goes.
 *
 * XD01-578 — a failing source degrades only its own part: while NeutralOperator is down the kernel's order types still
 * load (the notice names `neutral-operator` as the source whose types are missing) and `/service-orders` lists the kernel's
 * orders, naming `neutral-operator` as the source it could not read, instead of saying the list could not be loaded.
 */
test.use({ persona: personas.kernelAdmin });

const run = promisify(execFile);
const compose = (...args: string[]) => run('docker', ['compose', '-p', composeProject, '-f', composeFile, ...args], { timeout: 180_000 });

const neutralOperatorOrderTypes = /^\/api\/v\/neutral-operator\/workflow\/order-types$/;
const notice = '.order-types-unavailable';
const sharedPole = { id: 'e2e-kernel-pole-001', lon: -47.8825, lat: -15.7942 };

async function neutralOperatorHealth(): Promise<string> {
  const { stdout } = await compose('ps', '--all', '--format', '{{.Health}}|{{.State}}', 'neutral-operator');
  return stdout.trim();
}

const kernelOrders = '/api/workflow/service-orders';
const orderNames = '.order-list .order-name';
const sourcesUnavailable = '.order-list-sources-unavailable';
const listLoadFailed = '.order-list-load-failed';

/** The persona's kernel token, as the signed-in page sent it to the kernel's API through the gateway. */
function kernelAuthorization(gateway: NetworkLog): string {
  const sent = gateway.matching(/^\/api\/(geoassets|workflow)\//).find(e => e.authorization?.startsWith('Bearer '));
  if (!sent?.authorization) throw new Error('the signed-in page sent no bearer token to the kernel through the gateway');
  return sent.authorization;
}

/** Client-side navigation of the running app (Blazor's own navigateTo): no reload, so no new boot. */
async function navigateInApp(page: Page, path: string): Promise<void> {
  await page.evaluate(to => (window as unknown as { Blazor: { navigateTo(uri: string): void } }).Blazor.navigateTo(to), path);
  await page.waitForURL(url => url.pathname === path);
}

test('a signed-in boot survives NeutralOperator being down, and its order types are asked for on demand once it is back', async ({ page, persona, gateway }) => {
  const pageErrors: string[] = [];
  page.on('pageerror', error => pageErrors.push(error.message));
  const errorBanner = page.locator('#blazor-error-ui');

  // Signed out → the IdP's saved session → signed in: MSAL's token cache is now in this tab's sessionStorage.
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });

  // XD01-578: an order of the kernel's own, so the order list has something to show from the healthy source.
  const authorization = kernelAuthorization(gateway);
  const kernelOrder = { id: `e2e-xd01-578-${Date.now()}`, title: `XD01-578 kernel order ${Date.now()}`, orderTypeId: 'inspection' };
  const created = await page.request.post(`${gatewayUrl}${kernelOrders}`, { headers: { authorization }, data: kernelOrder });
  expect(created.status(), `the kernel creates ${kernelOrder.id} (${await created.text()})`).toBe(201);

  await compose('stop', 'neutral-operator');
  try {
    expect(await neutralOperatorHealth(), 'neutral-operator is stopped').toMatch(/exited/);

    const boot = gateway.mark();
    await page.reload();   // a signed-in boot: the same tab, so MSAL restores the session from sessionStorage

    const failed = await pollUntil('the signed-in boot asks NeutralOperator for its order types',
      async () => gateway.since(boot, neutralOperatorOrderTypes).map(e => e.status), statuses => statuses.length > 0);
    expect(failed.every(status => status >= 400), `NeutralOperator's order types fail while it is down (${failed.join(', ')})`).toBe(true);

    await expectSignedIn(page, persona);
    await expect(errorBanner, 'no error banner: the failure is not fatal').toBeHidden();

    // The map still works: the kernel's tiles draw a shared pole.
    if (await page.locator('.pcd-modal').isVisible()) await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
    await waitForMapIdle(page);
    await jumpTo(page, -47.8815, -15.7940, 16);
    await expectDrawnFrom(page, sharedPole, `${sharedPole.id} is drawn from the kernel's tiles`, sources => sources.includes('geoassets'));

    // Where service orders are offered: a non-fatal notice, and the page opening asked again (and failed again).
    const opened = gateway.mark();
    await navigateInApp(page, '/service-orders');
    await expect(page.locator(notice)).toBeVisible();
    // XD01-578: the kernel's types loaded; the notice names only the source whose types are missing.
    await expect(page.locator(notice), 'the notice names the unavailable source').toContainText('neutral-operator');
    // XD01-578: the list shows the kernel's orders and names the source it could not read, instead of failing as a whole.
    await expect(page.locator(orderNames).filter({ hasText: kernelOrder.title }), "the kernel's order is listed").toHaveCount(1);
    await expect(page.locator(sourcesUnavailable), 'the list names the unavailable source').toContainText('neutral-operator');
    await expect(page.locator(listLoadFailed), 'the list is not failed as a whole').toHaveCount(0);
    const listed = gateway.since(opened, /^\/api\/(workflow|v\/neutral-operator\/workflow)\/service-orders$/).map(e => `${new URL(e.url).pathname} ${e.status}`);
    console.log(`order lists while NeutralOperator is down: ${listed.join(', ')}`);
    const asked = await pollUntil('opening the page asks NeutralOperator again',
      async () => gateway.since(opened, neutralOperatorOrderTypes).map(e => e.status), statuses => statuses.length > 0);
    expect(asked.every(status => status >= 400), `it still fails (${asked.join(', ')})`).toBe(true);
    console.log(`NeutralOperator order types while it is down: boot ${failed.join(', ')}, page open ${asked.join(', ')}`);
    await expect(errorBanner).toBeHidden();
  } finally {
    await compose('start', 'neutral-operator');
  }

  await pollUntil('neutral-operator is healthy again', neutralOperatorHealth, health => health.startsWith('healthy|'), { timeout: mapTimeoutMs });

  // On demand: back on the map and into the service orders again — opening the page asks NeutralOperator at once (no
  // timer), and its answer now comes from NeutralOperator itself rather than the gateway's 502.
  await navigateInApp(page, '/');
  const reopened = gateway.mark();
  await navigateInApp(page, '/service-orders');
  const answers = await pollUntil('opening the page asks the restarted NeutralOperator for its order types',
    async () => gateway.since(reopened, neutralOperatorOrderTypes).map(e => e.status), statuses => statuses.length > 0);
  console.log(`NeutralOperator order types once it is back: ${answers.join(', ')}`);
  const expected = apiAudiencesOf(neutralOperatorScope);
  for (const exchange of gateway.since(reopened, neutralOperatorOrderTypes)) {
    const aud = audiences(bearerClaims(exchange.authorization));
    expect(aud.some(a => expected.includes(a)), `the restored session's token is for NeutralOperator's API (aud ${JSON.stringify(aud)})`).toBe(true);
  }
  expect(answers, `NeutralOperator answers its order types again (${answers.join(', ')})`).toEqual(answers.map(() => 200));
  await expect(page.locator(notice), 'its order types loaded: the notice goes').toBeHidden();
  // XD01-578: the list read NeutralOperator again: the kernel's order is still listed and no source is named.
  await expect(page.locator(orderNames).filter({ hasText: kernelOrder.title })).toHaveCount(1);
  await expect(page.locator(sourcesUnavailable), 'every source answered the list').toHaveCount(0);
  await expect(errorBanner).toBeHidden();
  expect(pageErrors, 'no uncaught error in the page').toEqual([]);

  const deleted = await page.request.delete(`${gatewayUrl}${kernelOrders}/${kernelOrder.id}`, { headers: { authorization } });
  expect(deleted.ok(), `the kernel deletes ${kernelOrder.id}`).toBe(true);
});
