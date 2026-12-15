import type { Locator, Page } from '@playwright/test';
import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { expectDrawnFrom, jumpTo, mapSnapshot, pagePointOf, waitForMapIdle } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { selectOnMap } from '../../support/silo';
import { pollUntil } from '../../support/wait';

/**
 * XD01-688 — a selected feature is framed against the part of the map the properties panel leaves visible, on the Web map
 * in MapLibre mode over the shared kernel's REST entry. The kernel entry is drawn from its vector tiles (it holds no
 * features, so the asset list is empty): the pole is selected by clicking it on the map, as a user does there. A pole
 * clicked where the desktop panel opens is panned out from under it without a zoom change; a pole clicked comfortably
 * inside the visible area doesn't move the map.
 */
test.use({ persona: personas.kernelAdmin });

/** A seeded shared pole (deploy/test/db/seed/kernel.sql), drawn from the kernel's tiles at MapLibre 16. */
const pole = { id: 'e2e-kernel-pole-002', name: 'Shared pole 002', lon: -47.8815, lat: -15.7937 };

type Box = { x: number; y: number; width: number; height: number };

function contains(box: Box, point: { x: number; y: number }): boolean {
  return point.x >= box.x && point.x <= box.x + box.width && point.y >= box.y && point.y <= box.y + box.height;
}

/** The last map's MapLibre camera. */
function camera(page: Page): Promise<{ zoom: number; lon: number; lat: number; moving: boolean }> {
  return page.evaluate(() => {
    const map = (window as unknown as {
      __e2eMaps: Array<{ getZoom(): number; getCenter(): { lng: number; lat: number }; isMoving(): boolean }>;
    }).__e2eMaps.at(-1)!;
    const centre = map.getCenter();
    return { zoom: map.getZoom(), lon: centre.lng, lat: centre.lat, moving: map.isMoving() };
  });
}

/**
 * Opens the kernel's map at MapLibre 16 (Leaflet 17, the point zoom: a point keeps it) with the pole `fromRight` px from
 * the map's right edge, and waits until the pole is drawn from the kernel's tiles so a click hits it.
 */
async function openKernelMapWithPole(page: Page, fromRight: number): Promise<void> {
  await signInWithSavedSession(page, personas.kernelAdmin);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await waitForMapIdle(page);
  await jumpTo(page, pole.lon, pole.lat, 16);
  await page.evaluate(offset => {
    const map = (window as unknown as { __e2eMaps: Array<{ getCanvas(): HTMLCanvasElement; panBy(offset: [number, number], options: object): void }> }).__e2eMaps.at(-1)!;
    map.panBy([-(map.getCanvas().clientWidth / 2 - offset), 0], { duration: 0 });
  }, fromRight);
  await waitForMapIdle(page);
  await expectDrawnFrom(page, pole, `${pole.id} is drawn from the kernel's tiles`, sources => sources.length > 0);
}

/** Waits until the camera has settled with the pole inside the map and outside the properties panel. */
async function expectFramedBesidePanel(page: Page, panel: Locator): Promise<{ zoom: number; lon: number; lat: number }> {
  const map = page.locator('.maplibregl-canvas').first();
  const settled = await pollUntil('the pole is in view, beside the properties panel, and the map has stopped moving', async () => {
    const [mapBox, panelBox, point, cam] = await Promise.all([map.boundingBox(), panel.boundingBox(), pagePointOf(page, pole.lon, pole.lat), camera(page)]);
    return { mapBox, panelBox, point, ...cam };
  }, s => !s.moving && !!s.mapBox && !!s.panelBox && contains(s.mapBox, s.point) && !contains(s.panelBox, s.point),
  { diagnose: () => mapSnapshot(page) });

  expect(contains(settled.mapBox!, settled.point), 'the pole is on the map').toBe(true);
  expect(contains(settled.panelBox!, settled.point), 'the pole is not under the properties panel').toBe(false);
  return settled;
}

test('a pole clicked where the properties panel opens is panned out from under it without a zoom change', async ({ page }) => {
  // 100 px from the right edge: under the desktop panel (300 px) once it opens.
  await openKernelMapWithPole(page, 100);
  const before = await camera(page);

  const panel = await selectOnMap(page, pole);
  const after = await expectFramedBesidePanel(page, panel);

  expect(after.zoom, 'a pan keeps the zoom').toBeCloseTo(before.zoom, 3);
  expect(after.lon, 'the map moved to bring the pole out from under the panel').toBeGreaterThan(before.lon);
});

test('a pole clicked comfortably inside the visible area does not move the map', async ({ page }) => {
  // Half-way between the left edge and where the panel will open: inside the visible area, far from its edges.
  const size = page.viewportSize();
  await openKernelMapWithPole(page, Math.round((size?.width ?? 1280) / 2));
  const before = await camera(page);

  const panel = await selectOnMap(page, pole);
  const after = await expectFramedBesidePanel(page, panel);

  expect(after.zoom, 'the zoom is unchanged').toBeCloseTo(before.zoom, 6);
  expect(after.lon, 'the centre is unchanged').toBeCloseTo(before.lon, 9);
  expect(after.lat, 'the centre is unchanged').toBeCloseTo(before.lat, 9);
});
