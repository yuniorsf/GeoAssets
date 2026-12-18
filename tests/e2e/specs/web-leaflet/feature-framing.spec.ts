import type { Page } from '@playwright/test';
import { createFeature, deleteFeature, kernelToken } from '../../support/api';
import { expect, test } from '../../support/fixtures';
import { leafletCamera, leafletJumpTo, leafletPagePointOf, leafletPanBy, waitForLeafletStable, type LeafletCamera } from '../../support/leaflet';
import { clickLeafletMap, openKernelLeafletMap, selectOnLeafletMap, sharedPoles } from '../../support/leaflet-map';
import { personas } from '../../support/personas';

/**
 * XD01-691 — a selected feature is framed (XD01-688, `panToFeature` in geoassets.js) on the Web map in Leaflet's render
 * modes, over the shared kernel's REST entry, against the part of the map the properties panel and the tool bar leave
 * visible: every case of the framing planner on a real Leaflet map, fast clicks, a selection during a zoom animation and
 * reduced motion. The line and the polygons are created through the API, away from the seeded poles, and deleted after.
 */
test.use({ persona: personas.kernelAdmin });

const lineType = '00000000-0000-0000-0000-000000000002';
const areaType = '00000000-0000-0000-0000-000000000003';

/** ~21 km of line east–west, a ~10 × 11 km area and a ~45 m area, each clear of the others and of the poles. */
const longLine = { id: 'e2e-xd01-691-long-line', name: 'XD01-691 long line', lon: -47.70, lat: -15.65 };
const largeArea = { id: 'e2e-xd01-691-large-area', name: 'XD01-691 large area', lon: -47.70, lat: -15.85 };
const smallArea = { id: 'e2e-xd01-691-small-area', name: 'XD01-691 small area', lon: -47.75, lat: -15.75 };

function square(lon: number, lat: number, half: number): number[][][] {
  return [[[lon - half, lat - half], [lon + half, lat - half], [lon + half, lat + half], [lon - half, lat + half], [lon - half, lat - half]]];
}

test.beforeAll(async () => {
  const token = await kernelToken(personas.kernelAdmin);
  for (const id of [longLine.id, largeArea.id, smallArea.id]) await deleteFeature(token, id);
  await createFeature(token, { ...longLine, assetTypeId: lineType, geometry: { type: 'LineString', coordinates: [[-47.80, -15.65], [-47.60, -15.65]] } });
  await createFeature(token, { ...largeArea, assetTypeId: areaType, geometry: { type: 'Polygon', coordinates: square(-47.70, -15.85, 0.05) } });
  await createFeature(token, { ...smallArea, assetTypeId: areaType, geometry: { type: 'Polygon', coordinates: square(-47.75, -15.75, 0.0002) } });
});

test.afterAll(async () => {
  const token = await kernelToken(personas.kernelAdmin);
  for (const id of [longLine.id, largeArea.id, smallArea.id]) await deleteFeature(token, id);
});

type Box = { x: number; y: number; width: number; height: number };
const contains = (box: Box, p: { x: number; y: number }) => p.x >= box.x && p.x <= box.x + box.width && p.y >= box.y && p.y <= box.y + box.height;

/** The map's area the properties panel leaves visible (the panel on the right on a desktop). */
async function visibleArea(page: Page): Promise<Box> {
  const map = (await page.locator('.leaflet-container').first().boundingBox())!;
  const panel = await page.locator('.properties-panel').boundingBox();
  return panel ? { ...map, width: Math.max(0, panel.x - map.x) } : map;
}

/** Waits for the camera to settle after a selection and returns it. */
async function settled(page: Page): Promise<LeafletCamera> {
  return waitForLeafletStable(page, 600);
}

/** The pixel box of a feature's bounds on the page. */
async function pixelBoundsOf(page: Page, west: number, south: number, east: number, north: number): Promise<Box> {
  const a = await leafletPagePointOf(page, west, north);
  const b = await leafletPagePointOf(page, east, south);
  return { x: a.x, y: a.y, width: b.x - a.x, height: b.y - a.y };
}

/** Records, frame by frame from now on, whether Leaflet animated a zoom (`zoomanim`) or a pan. */
async function recordMotion(page: Page): Promise<void> {
  await page.evaluate(() => {
    type LMap = { on(t: string, f: () => void): void; _panAnim?: { _inProgress?: boolean } };
    const w = window as unknown as { __e2eLeafletMaps: LMap[]; __e2eMotion: { zoomAnims: number; panFrames: number } };
    const map = w.__e2eLeafletMaps.at(-1)!;
    w.__e2eMotion = { zoomAnims: 0, panFrames: 0 };
    map.on('zoomanim', () => { w.__e2eMotion.zoomAnims++; });
    const tick = () => {
      if (map._panAnim?._inProgress) w.__e2eMotion.panFrames++;
      requestAnimationFrame(tick);
    };
    requestAnimationFrame(tick);
  });
}

function motion(page: Page): Promise<{ zoomAnims: number; panFrames: number }> {
  return page.evaluate(() => (window as unknown as { __e2eMotion: { zoomAnims: number; panFrames: number } }).__e2eMotion);
}

test('a pole comfortably inside the visible area does not move the map', async ({ page, persona }) => {
  const pole = sharedPoles[1];
  await openKernelLeafletMap(page, persona, pole, 17);
  // Half-way between the map's left edge and where the panel will open.
  await leafletPanBy(page, 150, 0);
  const before = await leafletCamera(page);

  await selectOnLeafletMap(page, pole);
  const after = await settled(page);

  expect(after.zoom).toBe(before.zoom);
  expect(after.lon).toBeCloseTo(before.lon, 9);
  expect(after.lat).toBeCloseTo(before.lat, 9);
});

test('a pole where the properties panel opens is panned out from under it without a zoom change', async ({ page, persona }) => {
  const pole = sharedPoles[1];
  await openKernelLeafletMap(page, persona, pole, 17);
  const map = (await page.locator('.leaflet-container').first().boundingBox())!;
  // 100 px from the map's right edge: under the desktop panel (300 px) once it opens.
  await leafletPanBy(page, -(map.width / 2 - 100), 0);
  const before = await leafletCamera(page);

  await selectOnLeafletMap(page, pole);
  const after = await settled(page);

  expect(after.zoom, 'a pan keeps the zoom').toBe(before.zoom);
  expect(contains(await visibleArea(page), await leafletPagePointOf(page, pole.lon, pole.lat)), 'the pole is beside the panel').toBe(true);
});

test('a pole selected far out is zoomed in to 17, and a pole at 18 is never zoomed out — only panned when hidden', async ({ page, persona }) => {
  const pole = sharedPoles[1];
  await openKernelLeafletMap(page, persona, pole, 14);
  await selectOnLeafletMap(page, pole);
  let after = await settled(page);
  expect(after.zoom, 'a point is shown at the point zoom').toBe(17);
  expect(contains(await visibleArea(page), await leafletPagePointOf(page, pole.lon, pole.lat))).toBe(true);
  await page.locator('.properties-panel').getByRole('button', { name: 'Cancel', exact: true }).click();

  await leafletJumpTo(page, pole.lon, pole.lat, 18);
  await leafletPanBy(page, 150, 0);
  const visibleBefore = await leafletCamera(page);
  await selectOnLeafletMap(page, pole);
  after = await settled(page);
  expect(after, 'at 18 a visible point does not move the map').toEqual(visibleBefore);
  await page.locator('.properties-panel').getByRole('button', { name: 'Cancel', exact: true }).click();

  const map = (await page.locator('.leaflet-container').first().boundingBox())!;
  await leafletJumpTo(page, pole.lon, pole.lat, 18);
  await leafletPanBy(page, -(map.width / 2 - 100), 0);
  await selectOnLeafletMap(page, pole);
  after = await settled(page);
  expect(after.zoom, 'at 18 a hidden point is panned, never zoomed out').toBe(18);
  expect(contains(await visibleArea(page), await leafletPagePointOf(page, pole.lon, pole.lat))).toBe(true);
});

test('a small area is zoomed in, a long line and a large area are zoomed out to about half the visible area', async ({ page, persona }) => {
  await openKernelLeafletMap(page, persona);

  await leafletJumpTo(page, smallArea.lon, smallArea.lat, 15);
  await selectOnLeafletMap(page, smallArea);
  let after = await settled(page);
  expect(after.zoom, 'the small area is zoomed in').toBeGreaterThan(15);
  await page.locator('.properties-panel').getByRole('button', { name: 'Cancel', exact: true }).click();

  const cases: Array<[typeof longLine, [number, number, number, number]]> = [
    [longLine, [-47.80, -15.65, -47.60, -15.65]],
    [largeArea, [-47.75, -15.90, -47.65, -15.80]],
  ];
  for (const [feature, bounds] of cases) {
    await leafletJumpTo(page, feature.lon, feature.lat, 15);
    await selectOnLeafletMap(page, feature);
    after = await settled(page);
    expect(after.zoom, `${feature.name} is zoomed out`).toBeLessThan(15);
    const visible = await visibleArea(page);
    const box = await pixelBoundsOf(page, ...bounds);
    expect(contains(visible, { x: box.x, y: box.y }) && contains(visible, { x: box.x + box.width, y: box.y + Math.max(box.height, 0) }),
      `${feature.name} is wholly in the visible area`).toBe(true);
    // Leaflet snaps to whole zooms, rounding down: between a quarter and a half of the visible width or height.
    const ratio = Math.max(box.width / visible.width, box.height / visible.height);
    expect(ratio, `${feature.name} fills about half the visible area`).toBeGreaterThan(0.2);
    expect(ratio).toBeLessThanOrEqual(0.55);
    await page.locator('.properties-panel').getByRole('button', { name: 'Cancel', exact: true }).click();
  }
});

test('fast clicks frame only the last feature, also when one lands during a zoom animation', async ({ page, persona }) => {
  const [first, second, third] = sharedPoles;
  await openKernelLeafletMap(page, persona, second, 17);
  const map = (await page.locator('.leaflet-container').first().boundingBox())!;
  // The first pole 10 px from the map's left edge, inside the visible area's 10 % margin (a pan); the second (~103 px)
  // and the third (~196 px) clear of it (no move). Clicked third, second, first in a row: only the last moves the map.
  const firstAt = await leafletPagePointOf(page, first.lon, first.lat);
  await leafletPanBy(page, firstAt.x - map.x - 10, 0);

  for (const pole of [third, second, first]) {
    const point = await leafletPagePointOf(page, pole.lon, pole.lat);
    await page.mouse.click(point.x, point.y);
  }
  const panel = page.locator('.properties-panel');
  await expect(panel.locator('input').first()).toHaveValue(first.name);
  await settled(page);
  const visible = await visibleArea(page);
  const landed = await leafletPagePointOf(page, first.lon, first.lat);
  expect(landed.x - visible.x, 'the last pole is framed clear of the left margin').toBeGreaterThan(0.1 * visible.width);
  expect(contains(visible, landed)).toBe(true);
  await panel.getByRole('button', { name: 'Cancel', exact: true }).click();

  // The zoom control's + zooms around the centre: the centred pole stays under the cursor during the animation.
  await leafletJumpTo(page, second.lon, second.lat, 16);
  const centre = await leafletPagePointOf(page, second.lon, second.lat);
  await page.locator('.leaflet-control-zoom-in').click();
  await page.mouse.click(centre.x, centre.y);
  await expect(panel.locator('input').first()).toHaveValue(second.name);
  const after = await settled(page);
  expect(after.zoom, 'the zoom animation lands').toBe(17);
  expect(contains(await visibleArea(page), await leafletPagePointOf(page, second.lon, second.lat)), 'the pole is framed').toBe(true);
});

for (const reducedMotion of ['no-preference', 'reduce'] as const) {
  test(`with prefers-reduced-motion: ${reducedMotion} a re-zoom and a pan ${reducedMotion === 'reduce' ? 'jump' : 'animate'}`, async ({ page, persona }) => {
    await page.emulateMedia({ reducedMotion });
    const pole = sharedPoles[1];
    await openKernelLeafletMap(page, persona, pole, 15);
    await recordMotion(page);

    await selectOnLeafletMap(page, pole);
    expect((await settled(page)).zoom).toBe(17);
    await page.locator('.properties-panel').getByRole('button', { name: 'Cancel', exact: true }).click();

    const map = (await page.locator('.leaflet-container').first().boundingBox())!;
    await leafletPanBy(page, -(map.width / 2 - 100), 0);
    await clickLeafletMap(page, pole);
    await settled(page);

    const seen = await motion(page);
    if (reducedMotion === 'reduce') expect(seen, 'nothing animates').toEqual({ zoomAnims: 0, panFrames: 0 });
    else {
      expect(seen.zoomAnims, 'the two-level re-zoom animates').toBeGreaterThan(0);
      expect(seen.panFrames, 'the pan animates').toBeGreaterThan(0);
    }
  });
}
