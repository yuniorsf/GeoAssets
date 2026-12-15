import type { Locator, Page } from '@playwright/test';
import { signInWithSavedSession } from '../../support/auth';
import { kernelApiUrl, mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { expectDrawnFrom, jumpTo, pagePointOf, vectorTilePath, waitForMapIdle, waitForTileCovering } from '../../support/map';
import type { NetworkLog } from '../../support/network';
import { personas, type Persona } from '../../support/personas';
import { connectRestEntry } from '../../support/pool';

/**
 * XD01-687 — the map's one tool bar (Navigate | Select ▾ | Draw ▾, its context strip and the selection chip) on the Web
 * map in MapLibre mode, on the shared kernel's REST entry: a typed point drawn from the Draw menu opens the new feature's
 * form and leaves the bar in Navigate; a box selection of the three seeded poles shows the chip in every mode; and the
 * chip's Create order opens the order form with that selection.
 */
test.use({ persona: personas.kernelAdmin });

/** The seeded "Poste" asset type (migration SeedDomainAssetTypesAndLayers), a point type. */
const posteTypeId = '00000000-0000-0000-0000-000000000004';

const sharedPoles = [
  { id: 'e2e-kernel-pole-001', lon: -47.8825, lat: -15.7942 },
  { id: 'e2e-kernel-pole-002', lon: -47.8815, lat: -15.7937 },
  { id: 'e2e-kernel-pole-003', lon: -47.8805, lat: -15.7942 },
];

/** An empty spot between the poles, where the new point is placed. */
const emptySpot = { lon: -47.8815, lat: -15.7949 };

async function openKernelMap(page: Page, persona: Persona, gateway: NetworkLog): Promise<Locator> {
  await signInWithSavedSession(page, persona);
  await connectRestEntry(page, { name: 'Kernel', url: kernelApiUrl });
  await waitForMapIdle(page);
  await jumpTo(page, -47.8815, -15.7942, 16);

  const tilePath = vectorTilePath('/tiles');
  for (const pole of sharedPoles) {
    await waitForTileCovering(page, gateway, tilePath, pole, `the kernel tile containing ${pole.id} is answered`);
    await expectDrawnFrom(page, pole, `${pole.id} is drawn from the kernel's vector tiles`, sources => sources.includes('geoassets'));
  }

  const bar = page.locator('.map-tool-bar');
  await expect(bar).toBeVisible();
  return bar;
}

/** Clicks a map position (the page point of a coordinate). */
async function clickMap(page: Page, at: { lon: number; lat: number }): Promise<void> {
  const point = await pagePointOf(page, at.lon, at.lat);
  await page.mouse.move(point.x, point.y, { steps: 5 });
  await page.mouse.click(point.x, point.y);
}

test('one bar replaces the draw and selection toolbars, and the map starts in Navigate', async ({ page, persona, gateway }) => {
  const bar = await openKernelMap(page, persona, gateway);

  await expect(page.locator('.draw-toolbar')).toHaveCount(0);
  await expect(page.locator('.selection-toolbar')).toHaveCount(0);
  await expect(page.locator('.map-tool-bar')).toHaveCount(1);
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(bar.locator('.map-tool-segment[data-segment="navigate"]')).toHaveAttribute('aria-pressed', 'true');
  await expect(bar.locator('.map-tool-segment[data-segment="draw"]')).toBeEnabled();
  await expect(bar.locator('.map-tool-context')).toHaveCount(0);
  await expect(bar.locator('.map-selection-chip')).toHaveCount(0);
});

test('a typed point drawn from the Draw menu opens its form and returns the bar to Navigate', async ({ page, persona, gateway }) => {
  const bar = await openKernelMap(page, persona, gateway);

  await bar.locator('.map-tool-caret[data-menu="draw"]').click();
  const menu = page.locator('.map-tool-menu[data-menu="draw"]');
  await expect(menu).toBeVisible();
  const search = menu.locator('input.map-draw-search');
  await expect(search).toBeFocused();
  await search.fill('Poste');
  await menu.locator(`.map-draw-group[data-group="points"] .map-draw-item[data-type-id="${posteTypeId}"]`).click();

  await expect(menu).toBeHidden();
  await expect(bar).toHaveAttribute('data-mode', 'draw');
  const context = bar.locator('.map-tool-context[data-context="draw"]');
  await expect(context).toContainText('Poste');
  await expect(context.locator('.map-tool-hint')).not.toBeEmpty();
  await expect(context.locator('.map-tool-cancel')).toBeVisible();

  await clickMap(page, emptySpot);

  const panel = page.locator('.properties-panel');
  await expect(panel.getByRole('heading', { name: 'New asset' })).toBeVisible({ timeout: mapTimeoutMs });
  await expect(panel.locator('select').first()).toHaveValue(posteTypeId);
  await expect(bar).toHaveAttribute('data-mode', 'navigate');

  // The new feature is not saved: the test leaves the shared catalog as seeded.
  await panel.getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(panel).toHaveCount(0);

  // The pick is remembered as a recent type, offered first the next time the menu opens.
  await bar.locator('.map-tool-caret[data-menu="draw"]').click();
  await expect(menu.locator(`.map-draw-group[data-group="recent"] .map-draw-item[data-type-id="${posteTypeId}"]`)).toBeVisible();
  await page.keyboard.press('Escape');
});

test('a box selection shows the chip in every mode, and the chip creates an order from it', async ({ page, persona, gateway }) => {
  const bar = await openKernelMap(page, persona, gateway);

  await bar.locator('.map-tool-caret[data-menu="select"]').click();
  await page.locator('.map-tool-menu[data-menu="select"] [data-tool="box"]').click();
  await expect(bar).toHaveAttribute('data-mode', 'select');
  await expect(bar.locator('.map-tool-context[data-context="select"] .map-tool-subtool[data-tool="box"]')).toHaveAttribute('aria-pressed', 'true');

  // Two clicks draw the rectangle around the three poles.
  await clickMap(page, { lon: -47.8840, lat: -15.7928 });
  await clickMap(page, { lon: -47.8790, lat: -15.7952 });

  const chip = bar.locator('.map-selection-chip');
  await expect(chip.locator('.map-selection-count')).toHaveText('3 selected', { timeout: mapTimeoutMs });
  await expect(bar, 'the selection tools stay armed after a selection').toHaveAttribute('data-mode', 'select');

  // Switching modes keeps the set: the chip stays in Navigate and in Draw.
  await bar.locator('.map-tool-segment[data-segment="navigate"]').click();
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(chip.locator('.map-selection-count')).toHaveText('3 selected');

  await bar.locator('.map-tool-caret[data-menu="draw"]').click();
  await page.locator('.map-tool-menu[data-menu="draw"] .map-draw-item[data-geometry="point"]').click();
  await expect(bar).toHaveAttribute('data-mode', 'draw');
  await expect(chip.locator('.map-selection-count')).toHaveText('3 selected');

  // Esc returns to Navigate and cancels the unfinished drawing.
  await page.keyboard.press('Escape');
  await expect(bar).toHaveAttribute('data-mode', 'navigate');
  await expect(chip.locator('.map-selection-count')).toHaveText('3 selected');

  await chip.locator('.map-selection-order').click();
  await expect(page).toHaveURL(/service-orders\?fromSelection=true/);
  await expect(page.getByRole('heading', { name: '+ New order' })).toBeVisible({ timeout: mapTimeoutMs });
});
