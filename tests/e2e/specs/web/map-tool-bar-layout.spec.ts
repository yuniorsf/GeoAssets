import type { Locator, Page } from '@playwright/test';
import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { expectDrawnFrom, jumpTo, waitForMapIdle } from '../../support/map';
import { personas } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';
import { selectOnMap } from '../../support/silo';

/**
 * XD01-691 — the map's tool bar (XD01-687) never covers MapLibre's own controls — the NavigationControl (top-left), the
 * attribution (bottom-right), and any other control MapLibre lays out (`.maplibregl-ctrl`) — at desktop, tablet and phone
 * widths, with and without the properties panel open, over the shared kernel's REST entry. Screenshots are attached.
 */
test.use({ persona: personas.kernelAdmin });

const pole = { id: 'e2e-kernel-pole-002', lon: -47.8815, lat: -15.7937 };

type Box = { x: number; y: number; width: number; height: number };

function overlaps(a: Box, b: Box): boolean {
  return a.x < b.x + b.width && b.x < a.x + a.width && a.y < b.y + b.height && b.y < a.y + a.height;
}

async function boxesOf(locator: Locator): Promise<Box[]> {
  const boxes: Box[] = [];
  for (const element of await locator.all()) {
    const box = await element.boundingBox();
    if (box && box.width > 0 && box.height > 0) boxes.push(box);
  }
  return boxes;
}

async function expectBarClearOfControls(page: Page, what: string): Promise<void> {
  const bar = await boxesOf(page.locator('.map-tool-bar'));
  expect(bar, `${what}: the bar is shown`).toHaveLength(1);
  await expect(page.locator('.maplibregl-ctrl-top-left .maplibregl-ctrl-zoom-in'), `${what}: the NavigationControl is shown`).toBeVisible();
  await expect(page.locator('.maplibregl-ctrl-attrib'), `${what}: the attribution is shown`).toBeVisible();
  for (const control of await boxesOf(page.locator('.maplibregl-ctrl'))) {
    expect(overlaps(bar[0], control), `${what}: the bar covers no map control (${JSON.stringify({ bar: bar[0], control })})`).toBe(false);
  }
}

for (const width of [1440, 1024, 768, 400]) {
  test(`at ${width} px the bar covers no MapLibre control, with and without the properties panel`, async ({ page, persona }) => {
    await page.setViewportSize({ width, height: 900 });
    await signInWithSavedSession(page, persona);
    await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
    await waitForMapIdle(page);
    await jumpTo(page, pole.lon, pole.lat, 16);
    await expectDrawnFrom(page, pole, `${pole.id} is drawn from the kernel's tiles`, sources => sources.length > 0);

    await expectBarClearOfControls(page, `${width} px`);
    await test.info().attach(`bar-MapLibre-${width}.png`, { body: await page.screenshot(), contentType: 'image/png' });

    await selectOnMap(page, pole);
    await expectBarClearOfControls(page, `${width} px, properties panel open`);
    await test.info().attach(`bar-MapLibre-${width}-panel.png`, { body: await page.screenshot(), contentType: 'image/png' });
  });
}
