import type { Locator, Page } from '@playwright/test';
import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { expectDrawnFrom, jumpTo, waitForMapIdle } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { selectOnMap } from '../../support/silo';

/**
 * XD01-694 / XD01-695 — where the map tool bar's menus and the properties panel land on narrow screens, on the Web map in
 * MapLibre mode over the shared kernel's REST entry.
 *
 * XD01-694: the tool dock is a size container, and Android's WebView gives a size container layout containment, so a
 * `position: fixed` descendant is placed in the dock instead of the viewport — the phone sheets were drawn off the top of
 * the screen and the backdrop covered only the dock. Desktop Chromium does not do that, so each test here gives the dock
 * that containment while it is a size container (`withWebViewContainment`), as the WebView does.
 *
 * XD01-695: with the properties panel open, the dock lost the panel's 320 px from a map already narrowed by the sidebar,
 * and on a tablet in portrait the bar spilled over the zoom control, the sidebar and the panel.
 */
test.use({ persona: personas.kernelAdmin });

/** A seeded shared pole (deploy/test/db/seed/kernel.sql), drawn from the kernel's tiles at MapLibre 16. */
const pole = { id: 'e2e-kernel-pole-002', lon: -47.8815, lat: -15.7937 };

type Box = { x: number; y: number; width: number; height: number };

const right = (b: Box) => b.x + b.width;
const bottom = (b: Box) => b.y + b.height;

function overlaps(a: Box, b: Box): boolean {
  return a.x < right(b) && b.x < right(a) && a.y < bottom(b) && b.y < bottom(a);
}

async function boxOf(locator: Locator): Promise<Box> {
  const box = await locator.boundingBox();
  expect(box, 'the element is laid out').not.toBeNull();
  return box!;
}

/** Gives the tool dock layout containment while it is a size container — what Android's WebView does (XD01-694). */
async function withWebViewContainment(page: Page): Promise<void> {
  await page.evaluate(() => {
    for (const dock of document.querySelectorAll<HTMLElement>('.map-tool-dock')) {
      dock.style.contain = getComputedStyle(dock).containerType === 'normal' ? '' : 'layout';
    }
  });
}

async function openKernelMap(page: Page, viewport: { width: number; height: number }): Promise<Locator> {
  await signInWithSavedSession(page, personas.kernelAdmin);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await page.setViewportSize(viewport);
  await waitForMapIdle(page);
  await jumpTo(page, pole.lon, pole.lat, 16);
  await waitForMapIdle(page);

  const bar = page.locator('.map-tool-bar');
  await expect(bar).toBeVisible();
  await withWebViewContainment(page);
  return bar;
}

async function openMenu(page: Page, bar: Locator, name: 'select' | 'draw'): Promise<Locator> {
  await bar.locator(`.map-tool-caret[data-menu="${name}"]`).click();
  const menu = page.locator(`.map-tool-menu[data-menu="${name}"]`);
  await expect(menu).toBeVisible();
  return menu;
}

for (const name of ['select', 'draw'] as const) {
  test(`on a phone the ${name} menu is a sheet along the bottom of the screen, and a tap beside it closes it`, async ({ page }, testInfo) => {
    const viewport = { width: 412, height: 839 };
    const bar = await openKernelMap(page, viewport);
    const menu = await openMenu(page, bar, name);
    await testInfo.attach(`phone-${name}-sheet`, { body: await page.screenshot(), contentType: 'image/png' });

    const sheet = await boxOf(menu);
    const segments = await boxOf(bar.locator('.map-tool-segments'));
    expect(sheet.y, 'the sheet starts inside the screen').toBeGreaterThanOrEqual(0);
    expect(Math.abs(bottom(sheet) - viewport.height), 'the sheet sits on the bottom of the screen').toBeLessThanOrEqual(1);
    expect(sheet.x, 'the sheet starts inside the screen').toBeGreaterThanOrEqual(0);
    expect(right(sheet), 'the sheet ends inside the screen').toBeLessThanOrEqual(viewport.width);
    expect(overlaps(sheet, segments), 'the sheet leaves the bar\'s segments uncovered').toBe(false);

    const backdrop = await boxOf(page.locator('.map-tool-backdrop'));
    expect(backdrop.x <= 0 && backdrop.y <= 0 && right(backdrop) >= viewport.width && bottom(backdrop) >= viewport.height,
      'the backdrop covers the whole screen').toBe(true);

    const tap = { x: viewport.width / 2, y: (bottom(segments) + sheet.y) / 2 };
    expect(await page.evaluate(({ x, y }) => document.elementFromPoint(x, y)?.className ?? null, tap),
      'a tap between the bar and the sheet lands on the backdrop').toContain('map-tool-backdrop');
    await page.mouse.click(tap.x, tap.y);
    await expect(menu).toBeHidden();
  });
}

test('on a desktop a click on the map far from an open menu closes it', async ({ page }) => {
  const bar = await openKernelMap(page, { width: 1440, height: 900 });
  const menu = await openMenu(page, bar, 'select');

  const map = await boxOf(page.locator('.map-area'));
  const far = { x: right(map) - 40, y: bottom(map) - 40 };
  expect(overlaps(await boxOf(menu), { ...far, width: 1, height: 1 }), 'the point is outside the menu').toBe(false);
  await page.mouse.click(far.x, far.y);
  await expect(menu).toBeHidden();
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
});

test('on a tablet in portrait the open properties panel is a bottom sheet and the bar keeps clear of everything', async ({ page }, testInfo) => {
  const viewport = { width: 800, height: 1196 };
  const bar = await openKernelMap(page, viewport);
  await expectDrawnFrom(page, pole, `${pole.id} is drawn from the kernel's tiles`, sources => sources.length > 0);
  const panel = await selectOnMap(page, pole);
  await expect(page.locator('.map-tool-dock')).toHaveClass(/map-tool-dock-beside-panel/);
  await testInfo.attach('tablet-portrait-panel', { body: await page.screenshot(), contentType: 'image/png' });

  const map = await boxOf(page.locator('.map-area'));
  const sheet = await boxOf(panel);
  expect(Math.abs(sheet.x - map.x), 'the panel starts at the map\'s left edge').toBeLessThanOrEqual(1);
  expect(Math.abs(right(sheet) - right(map)), 'the panel ends at the map\'s right edge').toBeLessThanOrEqual(1);
  expect(Math.abs(bottom(sheet) - bottom(map)), 'the panel sits on the map\'s bottom').toBeLessThanOrEqual(1);

  const obstacles: Array<[string, Box]> = [
    ['the properties panel', sheet],
    ['the sidebar', await boxOf(page.locator('.sidebar'))],
  ];
  const controls = page.locator('.maplibregl-ctrl');
  for (let i = 0; i < await controls.count(); i++) {
    const control = controls.nth(i);
    if (await control.isVisible()) obstacles.push([`map control ${i}`, await boxOf(control)]);
  }

  const targets = bar.locator('.map-tool-segment, .map-tool-caret');
  expect(await targets.count(), 'the bar has its segments and carets').toBeGreaterThanOrEqual(5);
  for (let i = 0; i < await targets.count(); i++) {
    const target = await boxOf(targets.nth(i));
    expect(target.width, `target ${i} is at least 44 px wide`).toBeGreaterThanOrEqual(44);
    expect(target.height, `target ${i} is at least 44 px high`).toBeGreaterThanOrEqual(44);
    expect(target.x >= map.x && right(target) <= right(map), `target ${i} is inside the map`).toBe(true);
    for (const [what, box] of obstacles) expect(overlaps(target, box), `target ${i} is clear of ${what}`).toBe(false);
  }
});
