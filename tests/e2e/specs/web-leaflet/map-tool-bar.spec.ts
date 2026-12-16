import type { Locator, Page } from '@playwright/test';
import { mapRenderMode, mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { leafletJumpTo } from '../../support/leaflet';
import { clickLeafletMap, openKernelLeafletMap, selectOnLeafletMap, sharedPoles } from '../../support/leaflet-map';
import { personas } from '../../support/personas';

/**
 * XD01-691 — the map's one tool bar (XD01-687) on the Web map in Leaflet's render modes (Leaflet SVG and Canvas,
 * `scripts/test-e2e.sh --map-render-mode Leaflet|Canvas`), over the shared kernel's REST entry: the bar never covers
 * Leaflet's own controls at any width, every geometry is drawn with Geoman and hands the bar back to Navigate, Esc tells
 * an unfinished box or fence (read from Geoman's internals, `_gestureInProgress` in geoassets.js) from none, and box and
 * fence selections select the seeded poles.
 */
test.use({ persona: personas.kernelAdmin });

type Box = { x: number; y: number; width: number; height: number };

function overlaps(a: Box, b: Box): boolean {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
}

/** The boxes of the elements a selector matches that are on screen. */
async function boxesOf(locator: Locator): Promise<Box[]> {
  const boxes: Box[] = [];
  for (const element of await locator.all()) {
    const box = await element.boundingBox();
    if (box && box.width > 0 && box.height > 0) boxes.push(box);
  }
  return boxes;
}

/** Leaflet's controls (zoom, attribution) and Geoman's toolbar, if any: what the bar must leave uncovered. */
const mapControls = '.leaflet-control-zoom, .leaflet-control-attribution, .leaflet-pm-toolbar';

async function expectBarClearOfControls(page: Page, what: string): Promise<void> {
  const bar = await boxesOf(page.locator('.map-tool-bar'));
  expect(bar, `${what}: the bar is shown`).toHaveLength(1);
  const controls = await boxesOf(page.locator(mapControls));
  expect(controls.length, `${what}: the zoom control and the attribution are shown`).toBeGreaterThanOrEqual(2);
  for (const control of controls) expect(overlaps(bar[0], control), `${what}: the bar covers no map control (${JSON.stringify({ bar: bar[0], control })})`).toBe(false);
  const map = await page.locator('.leaflet-container').first().boundingBox();
  expect(map, `${what}: the map is laid out`).not.toBeNull();
  expect(bar[0].x >= map!.x && bar[0].x + bar[0].width <= map!.x + map!.width, `${what}: the bar is inside the map`).toBe(true);
}

for (const width of [1440, 1024, 768, 400]) {
  test(`at ${width} px the bar covers neither Leaflet's zoom control nor the attribution, with and without the properties panel`, async ({ page, persona }) => {
    await page.setViewportSize({ width, height: 900 });
    await openKernelLeafletMap(page, persona);
    await expectBarClearOfControls(page, `${width} px`);
    await test.info().attach(`bar-${mapRenderMode}-${width}.png`, { body: await page.screenshot(), contentType: 'image/png' });

    const pole = sharedPoles[1];
    await leafletJumpTo(page, pole.lon, pole.lat, 17);
    await selectOnLeafletMap(page, pole);
    await expectBarClearOfControls(page, `${width} px, properties panel open`);
    await test.info().attach(`bar-${mapRenderMode}-${width}-panel.png`, { body: await page.screenshot(), contentType: 'image/png' });
  });
}

/** Two places on the map clear of the poles, and a triangle between them, where shapes are drawn. */
const spots = {
  a: { lon: -47.8830, lat: -15.7952 },
  b: { lon: -47.8815, lat: -15.7956 },
  c: { lon: -47.8800, lat: -15.7950 },
};

async function armUntypedDraw(page: Page, bar: Locator, geometry: 'point' | 'line' | 'polygon'): Promise<void> {
  await bar.locator('.map-tool-caret[data-menu="draw"]').click();
  await page.locator(`.map-tool-menu[data-menu="draw"] .map-draw-item[data-geometry="${geometry}"]`).click();
  await expect(bar).toHaveAttribute('data-mode', 'draw');
  await expect(bar.locator('.map-tool-context[data-context="draw"]')).toBeVisible();
}

/** Geoman's draw mode is on (a drawing armed or in progress). */
function geomanDrawing(page: Page): Promise<boolean> {
  return page.evaluate(() => {
    const map = (window as unknown as { __e2eLeafletMaps: Array<{ pm: { globalDrawModeEnabled(): boolean } }> }).__e2eLeafletMaps.at(-1)!;
    return map.pm.globalDrawModeEnabled();
  });
}

async function expectNewAssetFormThenCancel(page: Page, bar: Locator): Promise<void> {
  const panel = page.locator('.properties-panel');
  await expect(panel.getByRole('heading', { name: 'New asset' })).toBeVisible({ timeout: mapTimeoutMs });
  await expect(bar, 'a finished drawing hands the bar back to Navigate').toHaveAttribute('data-mode', 'navigate');
  expect(await geomanDrawing(page), 'Geoman is no longer drawing').toBe(false);
  // Nothing is saved: the shared catalog stays as seeded.
  await panel.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(panel).toHaveCount(0);
}

test('a line, a polygon and a point drawn with Geoman each open the new feature form and return the bar to Navigate', async ({ page, persona }) => {
  const bar = await openKernelLeafletMap(page, persona);

  // A line ends on a second click on its last vertex.
  await armUntypedDraw(page, bar, 'line');
  await clickLeafletMap(page, spots.a);
  await clickLeafletMap(page, spots.b);
  await clickLeafletMap(page, spots.b);
  await expectNewAssetFormThenCancel(page, bar);

  // A polygon ends on a click on its first vertex.
  await armUntypedDraw(page, bar, 'polygon');
  await clickLeafletMap(page, spots.a);
  await clickLeafletMap(page, spots.b);
  await clickLeafletMap(page, spots.c);
  await clickLeafletMap(page, spots.a);
  await expectNewAssetFormThenCancel(page, bar);

  // A point is placed by one click; Geoman's marker draw would go on placing points, so the bar must end it.
  await armUntypedDraw(page, bar, 'point');
  await clickLeafletMap(page, spots.a);
  await expectNewAssetFormThenCancel(page, bar);
});

test('N, S and D switch tools mid-drawing and drop the unfinished line; Esc cancels it without a form', async ({ page, persona }) => {
  const bar = await openKernelLeafletMap(page, persona);
  const panel = page.locator('.properties-panel');

  for (const [key, mode] of [['n', 'navigate'], ['s', 'select'], ['d', 'draw'], ['Escape', 'navigate']] as const) {
    await armUntypedDraw(page, bar, 'line');
    await clickLeafletMap(page, spots.a);
    await clickLeafletMap(page, spots.b);
    await page.keyboard.press(key);
    await expect(bar, `${key} mid-line`).toHaveAttribute('data-mode', mode);
    await expect(panel, `${key} mid-line opens no form`).toHaveCount(0);
    if (mode !== 'draw') await expect.poll(() => geomanDrawing(page), { message: `${key} ends Geoman's line` }).toBe(false);
    if (mode === 'select') await page.keyboard.press('n');
    if (mode === 'draw') {
      // D re-arms the last draw choice: a fresh line, no vertex of the dropped one left.
      await clickLeafletMap(page, spots.c);
      await page.keyboard.press('Escape');
      await expect(bar).toHaveAttribute('data-mode', 'navigate');
    }
  }
  await expect(panel).toHaveCount(0);
});

async function armSelectTool(page: Page, bar: Locator, tool: 'box' | 'fence'): Promise<void> {
  await bar.locator('.map-tool-caret[data-menu="select"]').click();
  await page.locator(`.map-tool-menu[data-menu="select"] [data-tool="${tool}"]`).click();
  await expect(bar).toHaveAttribute('data-mode', 'select');
}

const corners = {
  nw: { lon: -47.8840, lat: -15.7928 },
  ne: { lon: -47.8790, lat: -15.7928 },
  se: { lon: -47.8790, lat: -15.7952 },
  sw: { lon: -47.8840, lat: -15.7952 },
};

test('box and fence select the three poles; Esc with a box or fence begun keeps the selection, Esc without one clears it', async ({ page, persona }) => {
  const bar = await openKernelLeafletMap(page, persona);
  const count = bar.locator('.map-selection-chip .map-selection-count');

  // Box: two clicks span the rectangle.
  await armSelectTool(page, bar, 'box');
  await clickLeafletMap(page, corners.nw);
  await clickLeafletMap(page, corners.se);
  await expect(count).toHaveText('3 selected', { timeout: mapTimeoutMs });
  await expect(bar, 'the box tool stays armed').toHaveAttribute('data-mode', 'select');

  // A box begun (its first corner placed): Esc cancels it only.
  await clickLeafletMap(page, corners.nw);
  await page.keyboard.press('Escape');
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(count, 'Esc with a box begun keeps the selection').toHaveText('3 selected');

  // Fence: four corners, closed on the first; it replaces the selection with the same three poles.
  await armSelectTool(page, bar, 'fence');
  for (const corner of [corners.nw, corners.ne, corners.se, corners.sw, corners.nw]) await clickLeafletMap(page, corner);
  await expect(count).toHaveText('3 selected', { timeout: mapTimeoutMs });

  // A fence begun (two vertices placed): Esc cancels it only.
  await clickLeafletMap(page, corners.nw);
  await clickLeafletMap(page, corners.ne);
  await page.keyboard.press('Escape');
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(count, 'Esc with a fence begun keeps the selection').toHaveText('3 selected');

  // Without a gesture, Esc in Select clears it: the fence (S re-arms the last tool), then the box.
  await page.keyboard.press('s');
  await expect(bar).toHaveAttribute('data-mode', 'select');
  await page.keyboard.press('Escape');
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(bar.locator('.map-selection-chip'), 'Esc with the fence armed and nothing begun clears the selection').toHaveCount(0);

  await armSelectTool(page, bar, 'box');
  await clickLeafletMap(page, corners.nw);
  await clickLeafletMap(page, corners.se);
  await expect(count).toHaveText('3 selected', { timeout: mapTimeoutMs });
  await page.keyboard.press('Escape');
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(bar.locator('.map-selection-chip'), 'Esc with the box armed and nothing begun clears the selection').toHaveCount(0);
});
