import type { Locator, Page } from '@playwright/test';
import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl, mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { jumpTo, mapSnapshot, pagePointOf, waitForMapIdle } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { pollUntil } from '../../support/wait';

/**
 * XD01-688 — a feature selected from the asset list is framed against the part of the map the properties panel leaves
 * visible, on the Web map in MapLibre mode over the shared kernel's REST entry: a pole far off screen is brought into view
 * at the point zoom (Leaflet 17 = MapLibre 16), and a pole behind the panel is panned out from under it without a zoom
 * change. Either way it ends inside the map and not under `.properties-panel`.
 */
test.use({ persona: personas.kernelAdmin });

/** A seeded shared pole (deploy/test/db/seed/kernel.sql), listed by its name in the asset list. */
const pole = { id: 'e2e-kernel-pole-002', name: 'Shared pole 002', lon: -47.8815, lat: -15.7937 };

type Box = { x: number; y: number; width: number; height: number };

function contains(box: Box, point: { x: number; y: number }): boolean {
  return point.x >= box.x && point.x <= box.x + box.width && point.y >= box.y && point.y <= box.y + box.height;
}

async function openKernelMap(page: Page): Promise<void> {
  await signInWithSavedSession(page, personas.kernelAdmin);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await waitForMapIdle(page);
}

/** The map's MapLibre zoom and whether its camera is still moving. */
function camera(page: Page): Promise<{ zoom: number; moving: boolean }> {
  return page.evaluate(() => {
    const map = (window as unknown as { __e2eMaps: Array<{ getZoom(): number; isMoving(): boolean }> }).__e2eMaps.at(-1)!;
    return { zoom: map.getZoom(), moving: map.isMoving() };
  });
}

/** Selects the pole from the asset list (the sidebar's default panel) and waits for its properties panel. */
async function selectFromList(page: Page): Promise<Locator> {
  const row = page.locator('.asset-list .asset-list-item', { hasText: pole.name });
  await expect(row).toBeVisible({ timeout: mapTimeoutMs });
  await row.click();
  await expect(row).toHaveClass(/selected/);
  const panel = page.locator('.properties-panel');
  await expect(panel).toBeVisible({ timeout: mapTimeoutMs });
  return panel;
}

/** Waits until the camera has settled with the pole inside the map and outside the properties panel; returns the zoom. */
async function expectFramedBesidePanel(page: Page, panel: Locator): Promise<number> {
  const map = page.locator('.maplibregl-canvas').first();
  const settled = await pollUntil('the pole is in view, beside the properties panel, and the map has stopped moving', async () => {
    const [mapBox, panelBox, point, cam] = await Promise.all([map.boundingBox(), panel.boundingBox(), pagePointOf(page, pole.lon, pole.lat), camera(page)]);
    return { mapBox, panelBox, point, ...cam };
  }, s => !s.moving && !!s.mapBox && !!s.panelBox && contains(s.mapBox, s.point) && !contains(s.panelBox, s.point),
  { diagnose: () => mapSnapshot(page) });

  expect(contains(settled.mapBox!, settled.point), 'the pole is on the map').toBe(true);
  expect(contains(settled.panelBox!, settled.point), 'the pole is not under the properties panel').toBe(false);
  return settled.zoom;
}

test('a pole far off screen, selected from the list, is brought into view at the point zoom beside the panel', async ({ page }) => {
  await openKernelMap(page);
  // MapLibre 12 = Leaflet 13, kilometres away from the pole.
  await jumpTo(page, -47.70, -15.65, 12);

  const panel = await selectFromList(page);
  const zoom = await expectFramedBesidePanel(page, panel);

  expect(zoom, 'a point below Leaflet 17 is zoomed to 17 (MapLibre 16)').toBeCloseTo(16, 1);
});

test('a pole behind the properties panel is panned out from under it without a zoom change', async ({ page }) => {
  await openKernelMap(page);
  // MapLibre 17 = Leaflet 18: a point at or above the point zoom keeps it. The pole is placed 100 px from the map's right
  // edge, where the desktop panel (300 px) opens.
  await jumpTo(page, pole.lon, pole.lat, 17);
  await page.evaluate(() => {
    const map = (window as unknown as { __e2eMaps: Array<{ getCanvas(): HTMLCanvasElement; panBy(offset: [number, number], options: object): void }> }).__e2eMaps.at(-1)!;
    map.panBy([-(map.getCanvas().clientWidth / 2 - 100), 0], { duration: 0 });
  });
  await waitForMapIdle(page);
  const before = await camera(page);

  const panel = await selectFromList(page);
  const zoom = await expectFramedBesidePanel(page, panel);

  expect(zoom, 'a pan keeps the zoom').toBeCloseTo(before.zoom, 3);
});
