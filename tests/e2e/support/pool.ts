import { expect, type Page } from '@playwright/test';

export interface RestEntry {
  /** The pool entry's name (the plugin's "Collection name"). */
  readonly name: string;
  /** The REST API base URL — the kernel's `/api/geoassets` on the gateway. */
  readonly url: string;
  /** A distributor silo's tenant domain (XD01-484), or none for the shared kernel. */
  readonly tenantDomain?: string;
}

/**
 * Connects the data source through the app's own first-launch dialog (MainLayout's ProviderConnectDialog in boot mode):
 * the REST API plugin with its URL and optional silo tenant domain — the entry becomes the pool's active one. The fields
 * are found by their placeholders (RestProviderPlugin's ConfigFields) and committed with Tab (Blazor binds on change).
 */
export async function connectRestEntry(page: Page, entry: RestEntry): Promise<void> {
  const dialog = page.locator('.pcd-modal');
  await expect(dialog).toBeVisible({ timeout: 60_000 });
  await dialog.locator('.pcd-plugin-item', { hasText: 'REST API' }).click();

  const field = async (placeholder: string, value: string) => {
    const input = dialog.getByPlaceholder(placeholder, { exact: true });
    await input.fill(value);
    await input.press('Tab');
  };
  await field('Remote collection', entry.name);
  await field('https://api.example.com/api/geoassets', entry.url);
  if (entry.tenantDomain) await field('coelba.local', entry.tenantDomain);

  await dialog.getByRole('button', { name: 'Connect', exact: true }).click();
  await expect(dialog).toBeHidden({ timeout: 60_000 });
}
