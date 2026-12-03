import { signInWithSavedSession } from '../../support/auth';
import { expect, test } from '../../support/fixtures';
import { personas } from '../../support/personas';

/**
 * Spec 1, part two — a saved sign-in (XD01-532): the WebAssembly client boots signed out on its `/login` page, its
 * sign-in redirect comes straight back from the IdP — whose session the saved storage state holds — without its login
 * page, the top bar names the persona, and the first-launch data-source dialog waits for a choice.
 */
test.use({ persona: personas.cemarOperator });

test('a saved sign-in signs the Blazor client in without the IdP login page', async ({ page, persona }) => {
  await signInWithSavedSession(page, persona);

  expect(await page.evaluate(() => typeof (window as unknown as { Blazor?: unknown }).Blazor)).toBe('object');
  await expect(page.locator('.pcd-modal')).toBeVisible();
  await expect(page.locator('.pcd-plugin-item', { hasText: 'REST API' })).toBeVisible();
});
