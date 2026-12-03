import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { bearerClaims } from '../../support/jwt';
import { canvasColourCount, expectDrawnFrom, jumpTo, vectorTilePath, waitForMapIdle, waitForTileCovering, webGlInfo } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { pollUntil } from '../../support/wait';

/**
 * Spec 2 — the kernel's tiles in MapLibre mode (XD01-434/435/436): with a REST entry on the gateway, the map loads the
 * kernel's `/tiles/style.json` through the gateway with the signed-in persona's bearer token, fetches its vector tiles
 * with that token, and draws the shared catalog's seeded poles from them on a WebGL canvas.
 */
test.use({ persona: personas.kernelAdmin });

const sharedPoles = [
  { id: 'e2e-kernel-pole-001', lon: -47.8825, lat: -15.7942 },
  { id: 'e2e-kernel-pole-002', lon: -47.8815, lat: -15.7937 },
  { id: 'e2e-kernel-pole-003', lon: -47.8805, lat: -15.7942 },
];

test('the kernel style and vector tiles load through the gateway with the bearer and draw the shared poles', async ({ page, persona, gateway }) => {
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await waitForMapIdle(page);

  const gl = await webGlInfo(page);
  expect(gl.context, 'MapLibre draws on a WebGL 2 context').toBe('webgl2');
  expect(gl.width).toBeGreaterThan(0);
  expect(gl.height).toBeGreaterThan(0);

  await pollUntil('the kernel style is answered', async () => gateway.matching(/^\/tiles\/style\.json$/).length, count => count > 0);
  for (const style of gateway.matching(/^\/tiles\/style\.json$/)) {
    expect(style.status).toBe(200);
    expect(bearerClaims(style.authorization).preferred_username, 'the style request carries the persona token').toBe('kernel.admin@geoassets.test');
  }

  await jumpTo(page, -47.8815, -15.7940, 16);

  // Each pole waits for the kernel tile that contains it to be answered, then for MapLibre to draw it from the kernel set.
  const tilePath = vectorTilePath('/tiles');
  for (const pole of sharedPoles) {
    const tile = await waitForTileCovering(page, gateway, tilePath, pole, `the kernel tile containing ${pole.id} is answered`);
    expect([200, 204], `${tile.url} answers a tile (204 = empty)`).toContain(tile.status);
    await expectDrawnFrom(page, pole, `${pole.id} is drawn from the kernel's vector tiles`, sources => sources.includes('geoassets'));
  }

  const tiles = gateway.matching(tilePath);
  expect(tiles.length, 'vector tiles were requested').toBeGreaterThan(0);
  for (const tile of tiles) {
    expect([200, 204], `${tile.url} answers a tile (204 = empty)`).toContain(tile.status);
    expect(bearerClaims(tile.authorization).preferred_username, `${tile.url} carries the persona token`).toBe('kernel.admin@geoassets.test');
  }
  expect(await canvasColourCount(page), 'the canvas is not blank').toBeGreaterThan(1);
});
