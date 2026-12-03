import { expect, type Locator, type Page } from '@playwright/test';
import { signInWithSavedSession } from './auth';
import { kernelApiUrl } from './env';
import { jumpTo, pagePointOf, sourcesDrawing, waitForMapIdle } from './map';
import { cemarSilo, type Persona } from './personas';
import { connectRestEntry } from './pool';

export const siloTileSource = `geoassets-silo:${cemarSilo}/geoassets`;

/** Signs in, opens the app on the CEMAR silo alone (its REST entry active) and centres the map on a point of it. */
export async function openCemarSilo(page: Page, persona: Persona, centre: { lon: number; lat: number }): Promise<void> {
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'CEMAR', url: kernelApiUrl, tenantDomain: cemarSilo });
  await waitForMapIdle(page);
  await jumpTo(page, centre.lon, centre.lat, 16);
}

/** Waits until the feature is drawn from the silo's tiles, so a click on its position hits it. */
export async function expectDrawnFromSiloTiles(page: Page, feature: { id: string; lon: number; lat: number }): Promise<void> {
  await expect.poll(() => sourcesDrawing(page, feature),
    { message: `${feature.id} is drawn from the silo tiles` }).toContain(siloTileSource);
}

/** Clicks the feature on the map (MapLibre hit test → OnFeatureClickedFromJs) and returns the properties panel. */
export async function selectOnMap(page: Page, feature: { lon: number; lat: number }): Promise<Locator> {
  const point = await pagePointOf(page, feature.lon, feature.lat);
  await page.mouse.click(point.x, point.y);
  const panel = page.locator('.properties-panel');
  await expect(panel.getByRole('heading', { name: 'Edit asset' })).toBeVisible();
  return panel;
}

/** Right-clicks the feature on the map and returns the open context menu. */
export async function openContextMenu(page: Page, feature: { lon: number; lat: number }): Promise<Locator> {
  const point = await pagePointOf(page, feature.lon, feature.lat);
  await page.mouse.click(point.x, point.y, { button: 'right' });
  const menu = page.locator('.map-context-menu');
  await expect(menu).toBeVisible();
  return menu;
}
