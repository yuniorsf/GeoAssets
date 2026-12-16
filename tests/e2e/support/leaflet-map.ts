import { expect, type Locator, type Page } from '@playwright/test';
import { signInWithSavedSession } from './auth';
import { kernelApiUrl, mapTimeoutMs } from './env';
import { expectLeafletDrawn, leafletJumpTo, leafletPagePointOf, waitForLeafletMap, waitForLeafletStable } from './leaflet';
import type { Persona } from './personas';
import { connectRestEntry } from './pool';

/**
 * XD01-691 — the shared steps of the Leaflet-mode web specs (specs/web-leaflet/): the kernel's REST entry, whose features
 * the Leaflet map draws as GeoJSON (no tile split: `MapInterop:LeafletTileSplit` is off), and map clicks by coordinate.
 */

/** The seeded shared poles (deploy/test/db/seed/kernel.sql). */
export const sharedPoles = [
  { id: 'e2e-kernel-pole-001', name: 'Shared pole 001', lon: -47.8825, lat: -15.7942 },
  { id: 'e2e-kernel-pole-002', name: 'Shared pole 002', lon: -47.8815, lat: -15.7937 },
  { id: 'e2e-kernel-pole-003', name: 'Shared pole 003', lon: -47.8805, lat: -15.7942 },
] as const;

/**
 * Signs in, connects the kernel's REST entry, lets the map fit the entry's features (the app's move once they first load)
 * and then centres it (Leaflet zoom) with the seeded poles drawn.
 */
export async function openKernelLeafletMap(page: Page, persona: Persona, centre = { lon: -47.8815, lat: -15.7942 }, zoom = 17): Promise<Locator> {
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await waitForLeafletMap(page);
  // The map fits the entry's features once they first load: let that move end before moving the map.
  await expectLeafletDrawn(page, sharedPoles.map(p => p.id));
  await waitForLeafletStable(page);
  await leafletJumpTo(page, centre.lon, centre.lat, zoom);
  await expectLeafletDrawn(page, sharedPoles.map(p => p.id));
  const bar = page.locator('.map-tool-bar');
  await expect(bar).toBeVisible();
  return bar;
}

/** Clicks a map position (the page point of a coordinate). */
export async function clickLeafletMap(page: Page, at: { lon: number; lat: number }): Promise<void> {
  const point = await leafletPagePointOf(page, at.lon, at.lat);
  await page.mouse.move(point.x, point.y, { steps: 3 });
  await page.mouse.click(point.x, point.y);
}

/**
 * Clicks a feature in Navigate (OnFeatureClickedFromJs) once the map draws it — after a move the viewport's features are
 * fetched and drawn again — and returns the properties panel showing it.
 */
export async function selectOnLeafletMap(page: Page, feature: { id: string; lon: number; lat: number; name: string }): Promise<Locator> {
  await expectLeafletDrawn(page, [feature.id]);
  await clickLeafletMap(page, feature);
  const panel = page.locator('.properties-panel');
  await expect(panel.getByRole('heading', { name: 'Edit asset' })).toBeVisible({ timeout: mapTimeoutMs });
  await expect(panel.locator('input').first()).toHaveValue(feature.name);
  return panel;
}
