import { test as setup } from '@playwright/test';
import { saveSignIn, signInThroughIdp } from '../../support/auth';
import { personas } from '../../support/personas';

/**
 * Spec 1, part one — interactive sign-in (XD01-532): for each persona the web specs use, the Blazor WebAssembly client
 * boots, MSAL.js sends the browser to the stack's IdP, the persona signs in on its login page, and the app comes back
 * signed in with the persona in its top bar. The sign-in is then saved for the other specs (storage state + MSAL's
 * sessionStorage cache), so they skip the IdP.
 */
for (const persona of Object.values(personas)) {
  setup(`sign in through the IdP as ${persona.username}`, async ({ page }) => {
    await signInThroughIdp(page, persona);
    await saveSignIn(page, persona);
  });
}
