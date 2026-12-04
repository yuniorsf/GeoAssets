import { execFile } from 'node:child_process';
import { promisify } from 'node:util';
import type { Page } from '@playwright/test';
import { expectSignedIn, signInWithSavedSession } from '../../support/auth';
import { composeFile, composeProject, kernelApiUrl, mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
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
 * retry — and once it answers them the notice goes. In this stack it answers 401 to the restored session's refreshed token
 * (the IdP mints it for the kernel scope only — the sign-in/scope side is XD01-569), so that last step is checked as
 * far as the request and recorded as a `known-limitation` annotation.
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
  expect(answers.every(status => status < 500), `NeutralOperator answers again, not the gateway (${answers.join(', ')})`).toBe(true);

  if (answers.includes(200)) {
    await expect(page.locator(notice), 'its order types loaded: the notice goes').toBeHidden();
  } else {
    // This stack's IdP mints the refreshed token for the sign-in's kernel scope only, so NeutralOperator refuses it (401):
    // the sign-in/scope side is XD01-569's. The client stays up, keeps the notice, and the retry asks again on demand.
    expect(answers, 'NeutralOperator refuses the refreshed token (XD01-569)').toContain(401);
    test.info().annotations.push({ type: 'known-limitation', description: 'NeutralOperator answered 401 to the restored session\'s token (XD01-569); the load on demand was made but refused' });
    await expect(page.locator(notice)).toBeVisible();
    const retried = gateway.mark();
    await page.locator(`${notice} .order-types-retry`).click();
    await pollUntil('the notice\'s retry asks NeutralOperator again',
      async () => gateway.since(retried, neutralOperatorOrderTypes).length, count => count > 0);
  }
  await expect(errorBanner).toBeHidden();
  expect(pageErrors, 'no uncaught error in the page').toEqual([]);
});
