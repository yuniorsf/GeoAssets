import { test as base } from '@playwright/test';
import { storageStatePath } from './auth';
import { installMapProbe } from './map';
import { personas, type Persona } from './personas';

/**
 * Every web spec runs as its `persona` (test.use({ persona })) with the sign-in the setup project saved (auth.setup.ts):
 * signInWithSavedSession then signs in without the IdP's login page. The MapLibre probe is installed in every page.
 */
export const test = base.extend<{ persona: Persona }>({
  persona: [personas.kernelAdmin, { option: true }],
  storageState: async ({ persona }, use) => {
    await use(storageStatePath(persona));
  },
  context: async ({ context }, use) => {
    await installMapProbe(context);
    await use(context);
  },
});

export { expect } from '@playwright/test';
