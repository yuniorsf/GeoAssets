import { test as base } from '@playwright/test';
import { storageStatePath } from './auth';
import { gatewayUrl } from './env';
import { installLeafletProbe } from './leaflet';
import { installMapProbe } from './map';
import { NetworkLog } from './network';
import { personas, type Persona } from './personas';

/**
 * Every web spec runs as its `persona` (test.use({ persona })) with the sign-in the setup project saved (auth.setup.ts):
 * signInWithSavedSession then signs in without the IdP's login page. The MapLibre and Leaflet probes (map.ts,
 * leaflet.ts — XD01-691) are installed in every page, and
 * `gateway` records the context's answers from the gateway's origin from the start (the map's style and tile requests
 * — the network evidence the map waits check before a draw, XD01-570).
 */
export const test = base.extend<{ persona: Persona; gateway: NetworkLog }>({
  persona: [personas.kernelAdmin, { option: true }],
  storageState: async ({ persona }, use) => {
    await use(storageStatePath(persona));
  },
  context: async ({ context }, use) => {
    await installMapProbe(context);
    await installLeafletProbe(context);
    await use(context);
  },
  gateway: async ({ context }, use) => {
    await use(new NetworkLog(context, url => url.origin === gatewayUrl));
  },
});

export { expect } from '@playwright/test';
