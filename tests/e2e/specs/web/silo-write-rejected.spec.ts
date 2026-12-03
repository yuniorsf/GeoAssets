import { mapTimeoutMs } from '../../support/env';
import { expect, test } from '../../support/fixtures';
import { expectDrawnFrom, layersFilteringOut } from '../../support/map';
import { cemarSilo, personas } from '../../support/personas';
import { expectDrawnFromSiloTiles, openCemarSilo, selectOnMap, siloTilePath, siloTileSource } from '../../support/silo';

/**
 * Spec 5 — a silo write the server refuses (XD01-494/495): the CEMAR partner reads every CEMAR feature (unscoped
 * features:read grant) but may edit only scope `e2e-scope-a` (deploy/test/db/seed/silo-cemar.sql). It opens a pole of
 * scope `e2e-scope-b` — editable, since it holds an edit grant — and moves it into `e2e-scope-a`: the client sends the
 * write (the new version is in scope), the silo refuses it with 403 (the stored version is not), the local copy rolls
 * back, the map shows `map.writeRejectedReason` (`.map-write-rejected`) and releases the feature's overlay, so its tile
 * copy — the server's version — is drawn again. Nothing is written, so the spec can run again on the same stack.
 */
test.use({ persona: personas.cemarPartner });

const scoped = { id: 'e2e-cemar-scoped-001', lon: -44.2998, lat: -2.5310 };

test('a write outside the grant scope is refused by the silo, reported and rolled back on the map', async ({ page, persona, gateway }) => {
  await openCemarSilo(page, persona, scoped);
  await expectDrawnFromSiloTiles(page, gateway, scoped);

  const panel = await selectOnMap(page, scoped);
  await expect(panel.getByRole('textbox').first()).toHaveValue('CEMAR scoped pole 001', { timeout: mapTimeoutMs });
  await expect(panel.getByRole('textbox', { name: 'Asset name' })).toBeEnabled();

  // Selected, the feature is drawn as the overlay over its hidden tile copy.
  await expectDrawnFrom(page, scoped, 'the selected feature is drawn as the overlay',
    sources => sources.length === 1 && sources[0] === 'geoassets-features');

  // CustomAttributeEditor: one Key/Value pair of text boxes per attribute.
  const keys = panel.getByRole('textbox', { name: 'Key' });
  await expect(keys).not.toHaveCount(0);
  const index = (await keys.evaluateAll(inputs => inputs.map(i => (i as HTMLInputElement).value))).indexOf('scopeId');
  expect(index, 'the form lists the scopeId attribute').toBeGreaterThanOrEqual(0);
  const valueInput = panel.getByRole('textbox', { name: 'Value' }).nth(index);
  await expect(valueInput).toHaveValue('e2e-scope-b');
  await valueInput.fill('e2e-scope-a');
  await valueInput.press('Tab');

  const put = page.waitForResponse(response =>
    response.request().method() === 'PUT' && new URL(response.url()).pathname === `/api/geoassets/features/${scoped.id}`,
  { timeout: mapTimeoutMs });
  const saved = gateway.mark();
  await panel.getByRole('button', { name: 'Save', exact: true }).click();
  expect((await put).status(), 'the silo refuses the write').toBe(403);

  const notice = page.locator('.map-write-rejected');
  await expect(notice).toBeVisible({ timeout: mapTimeoutMs });
  await expect(notice).toHaveAttribute('role', 'alert');
  await expect(notice).toContainText('The change was not saved: Not authorized to edit this feature. The map shows the saved version again.');

  // The overlay is released: the feature is drawn from the silo tiles again, not from the overlay source.
  const siloRequests = new RegExp(`^/silos/${cemarSilo.replace('.', '\\.')}/tiles/`);
  await expectDrawnFrom(page, scoped, 'the tile copy is drawn again and the overlay is gone',
    sources => sources.length === 1 && sources[0] === siloTileSource,
    async () => ({
      siloRequestsSinceSave: gateway.since(saved, siloRequests).map(e => `${e.status} ${new URL(e.url).pathname}`),
      siloTilesAnswered: gateway.matching(siloTilePath).length,
      siloLayersHidingIt: await layersFilteringOut(page, scoped.id, siloTileSource),
    }));
  expect(gateway.matching(new RegExp(`^/api/geoassets/features/${scoped.id}$`)).map(e => e.status), 'the silo read the feature, then refused the write')
    .toEqual(expect.arrayContaining([200, 403]));

  await notice.getByRole('button', { name: /dismiss/i }).click();
  await expect(notice).toBeHidden();
});
