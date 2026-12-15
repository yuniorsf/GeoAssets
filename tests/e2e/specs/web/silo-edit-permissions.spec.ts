import { mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { personas } from '../../support/personas';
import { expectDrawnFromSiloTiles, openCemarSilo, openContextMenu, selectOnMap } from '../../support/silo';

/**
 * Spec 4 — what the map offers on a silo follows the silo's own answer to `GET features/write-access` (XD01-494/495):
 * the CEMAR operator (Supervisor of the owner: features:edit, no features:delete) gets the map tool bar's Draw, an
 * editable form with Save and a context menu with Save but no Delete; a CEMAR member with the ReadOnly role gets Draw
 * disabled with its reason (XD01-687: the bar stays, Draw stays in place), a read-only form without Save and a context
 * menu with neither Save nor Delete.
 */
const pole = { id: 'e2e-cemar-pole-003', lon: -44.3008, lat: -2.5297 };

test.describe('a silo writer', () => {
  test.use({ persona: personas.cemarOperator });

  test('gets Draw, an editable form and Save (not Delete) in the context menu', async ({ page, persona, gateway }) => {
    await openCemarSilo(page, persona, pole);
    await expectDrawnFromSiloTiles(page, gateway, pole);

    await expect(page.locator('.map-tool-bar .map-tool-segment[data-segment="draw"]')).toBeEnabled();

    const panel = await selectOnMap(page, pole);
    await expect(panel.getByRole('textbox').first()).toHaveValue('CEMAR pole 003', { timeout: mapTimeoutMs });
    await expect(panel.getByRole('textbox', { name: 'Asset name' })).toBeEnabled();
    await expect(panel.getByRole('button', { name: '+ Add attribute' })).toBeEnabled();
    await expect(panel.getByRole('button', { name: 'Save', exact: true })).toBeVisible();

    const menu = await openContextMenu(page, pole);
    await expect(menu.getByRole('button', { name: /Properties/ })).toBeVisible();
    await expect(menu.getByRole('button', { name: /Save/ })).toBeVisible();
    await expect(menu.getByRole('button', { name: /Delete/ })).toHaveCount(0);
  });
});

test.describe('a silo reader without write access', () => {
  test.use({ persona: personas.cemarViewer });

  test('gets Draw disabled with its reason, a read-only form and no Save or Delete in the context menu', async ({ page, persona, gateway }) => {
    await openCemarSilo(page, persona, pole);
    await expectDrawnFromSiloTiles(page, gateway, pole);

    const panel = await selectOnMap(page, pole);
    await expect(panel.getByRole('textbox').first()).toHaveValue('CEMAR pole 003', { timeout: mapTimeoutMs });
    await expect(panel.getByRole('group')).toHaveAttribute('disabled');
    await expect(panel.getByRole('textbox', { name: 'Asset name' })).toBeDisabled();
    await expect(panel.getByRole('button', { name: '+ Add attribute' })).toBeDisabled();
    await expect(panel.getByRole('button', { name: 'Save', exact: true })).toHaveCount(0);
    await expect(panel.getByRole('button', { name: 'Cancel', exact: true })).toBeVisible();
    const draw = page.locator('.map-tool-bar .map-tool-segment[data-segment="draw"]');
    await expect(draw).toBeDisabled();
    await expect(draw).toHaveAttribute('title', /\S/);
    await expect(draw).toHaveAttribute('aria-description', /\S/);

    const menu = await openContextMenu(page, pole);
    await expect(menu.getByRole('button', { name: /Properties/ })).toBeVisible();
    await expect(menu.getByRole('button', { name: /Save/ })).toHaveCount(0);
    await expect(menu.getByRole('button', { name: /Delete/ })).toHaveCount(0);
  });
});
