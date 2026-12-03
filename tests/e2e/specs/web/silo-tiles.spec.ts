import { signInWithSavedSession } from '../../support/auth';
import { gatewayUrl, kernelApiUrl } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { bearerClaims } from '../../support/jwt';
import { jumpTo, sourcesDrawing, styleSummary, waitForMapIdle } from '../../support/map';
import { NetworkLog } from '../../support/network';
import { cemarSilo, personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';

/**
 * Spec 3 — a distributor silo's own tiles (XD01-483/484): a REST entry naming the `cemar.local` silo makes the map read
 * that silo's style at `/silos/cemar.local/tiles/style.json` on the gateway with the CEMAR operator's token, add its
 * sources and layers under ids scoped `geoassets-silo:cemar.local/…`, fetch its tiles under its own path with that token,
 * and draw the silo's seeded poles from them.
 */
test.use({ persona: personas.cemarOperator });

const prefix = `geoassets-silo:${cemarSilo}/`;
const cemarPoles = [
  { id: 'e2e-cemar-pole-001', lon: -44.3028, lat: -2.5297 },
  { id: 'e2e-cemar-pole-002', lon: -44.3018, lat: -2.5292 },
  { id: 'e2e-cemar-pole-003', lon: -44.3008, lat: -2.5297 },
  { id: 'e2e-cemar-pole-004', lon: -44.2998, lat: -2.5292 },
  { id: 'e2e-cemar-pole-005', lon: -44.2988, lat: -2.5297 },
];

test('a silo entry loads the silo style and tiles with the operator token under scoped ids', async ({ page, context, persona }) => {
  const gateway = new NetworkLog(context, url => url.origin === gatewayUrl);

  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'CEMAR', url: kernelApiUrl, tenantDomain: cemarSilo });
  await waitForMapIdle(page);

  const stylePath = new RegExp(`^/silos/${cemarSilo.replace('.', '\\.')}/tiles/style\\.json$`);
  await expect.poll(() => gateway.matching(stylePath).length, { message: 'the silo style was requested' }).toBeGreaterThan(0);
  for (const style of gateway.matching(stylePath)) {
    expect(style.status).toBe(200);
    const claims = bearerClaims(style.authorization);
    expect(claims.preferred_username, 'the silo style carries the CEMAR operator token').toBe('operator@cemar.test');
    expect(claims.org_id).toBe('c0000000-0000-4000-8000-000000000526');
  }

  const style = await styleSummary(page);
  const siloSources = style.sources.filter(id => id.startsWith(prefix));
  expect(siloSources, 'the silo vector source is scoped').toContain(`${prefix}geoassets`);
  expect(style.layers.filter(id => id.startsWith(prefix)).length, 'the silo layers are scoped').toBeGreaterThan(0);
  // The kernel's style is read too, but a map without a kernel entry shows none of its layers (XD01-486).
  expect(style.visibleLayerSources, 'no kernel tile layer is drawn').not.toContain('geoassets');
  expect(style.visibleLayerSources).toContain(`${prefix}geoassets`);

  await jumpTo(page, -44.3008, -2.5295, 16);

  const tilePath = new RegExp(`^/silos/${cemarSilo.replace('.', '\\.')}/tiles/.+/\\d+/\\d+/\\d+\\.mvt$`);
  await expect.poll(() => gateway.matching(tilePath).length, { message: 'the silo tiles were requested' }).toBeGreaterThan(0);
  for (const tile of gateway.matching(tilePath)) {
    expect([200, 204], `${tile.url} answers a tile (204 = empty)`).toContain(tile.status);
    expect(bearerClaims(tile.authorization).preferred_username, `${tile.url} carries the operator token`).toBe('operator@cemar.test');
  }

  for (const pole of cemarPoles) {
    await expect.poll(() => sourcesDrawing(page, pole),
      { message: `${pole.id} is drawn from the silo tiles` }).toContain(`${prefix}geoassets`);
  }
});
