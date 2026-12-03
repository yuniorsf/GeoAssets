import { expect, type Locator, type Page } from '@playwright/test';
import { signInWithSavedSession } from './auth';
import { kernelApiUrl, mapTimeoutMs } from './env';
import { expectDrawnFrom, jumpTo, pagePointOf, vectorTilePath, waitForMapIdle, waitForTileCovering, type MapFeature } from './map';
import type { NetworkLog } from './network';
import { cemarSilo, type Persona } from './personas';
import { connectRestEntry } from './pool';

export const siloTileSource = `geoassets-silo:${cemarSilo}/geoassets`;

/** The silo's vector tiles on the gateway: `/silos/cemar.local/tiles/{set}/{v}/{z}/{x}/{y}.mvt`. */
export const siloTilePath = vectorTilePath(`/silos/${cemarSilo}/tiles`);

/** Signs in, opens the app on the CEMAR silo alone (its REST entry active) and centres the map on a point of it. */
export async function openCemarSilo(page: Page, persona: Persona, centre: { lon: number; lat: number }): Promise<void> {
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'CEMAR', url: kernelApiUrl, tenantDomain: cemarSilo });
  await waitForMapIdle(page);
  await jumpTo(page, centre.lon, centre.lat, 16);
}

/**
 * Waits until the feature is drawn from the silo's tiles, so a click on its position hits it: first for the gateway's
 * answer to the silo tile that contains it (200, or 204 for an empty one), then for MapLibre to draw it from that set.
 */
export async function expectDrawnFromSiloTiles(page: Page, gateway: NetworkLog, feature: MapFeature): Promise<void> {
  const tile = await waitForTileCovering(page, gateway, siloTilePath, feature, `the silo tile containing ${feature.id} is answered`);
  expect([200, 204], `${tile.url} answers a tile (204 = empty)`).toContain(tile.status);
  await expectDrawnFrom(page, feature, `${feature.id} is drawn from the silo tiles`, sources => sources.includes(siloTileSource),
    async () => gateway.matching(siloTilePath).slice(-20).map(e => `${e.status} ${new URL(e.url).pathname}`));
}

/** Clicks the feature on the map (MapLibre hit test → OnFeatureClickedFromJs) and returns the properties panel. */
export async function selectOnMap(page: Page, feature: { lon: number; lat: number }): Promise<Locator> {
  const point = await pagePointOf(page, feature.lon, feature.lat);
  await page.mouse.click(point.x, point.y);
  const panel = page.locator('.properties-panel');
  await expect(panel.getByRole('heading', { name: 'Edit asset' })).toBeVisible({ timeout: mapTimeoutMs });
  return panel;
}

/** Right-clicks the feature on the map and returns the open context menu. */
export async function openContextMenu(page: Page, feature: { lon: number; lat: number }): Promise<Locator> {
  const point = await pagePointOf(page, feature.lon, feature.lat);
  await page.mouse.click(point.x, point.y, { button: 'right' });
  const menu = page.locator('.map-context-menu');
  await expect(menu).toBeVisible({ timeout: mapTimeoutMs });
  return menu;
}
