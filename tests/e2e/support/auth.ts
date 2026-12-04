import fs from 'node:fs/promises';
import path from 'node:path';
import { expect, type Page } from '@playwright/test';
import { authDir, idpUrl, password, webUrl } from './env';
import type { Persona } from './personas';

/**
 * Interactive sign-in of the Blazor WebAssembly client: the unauthenticated app shows its `/login` page, whose sign-in
 * button starts MSAL.js' redirect to the stack's IdP (oidc-server-mock behind the Entra-shaped TLS front,
 * `{authority}/authorize` → `/connect/authorize` → `/Account/Login`, deploy/test/idp/nginx.conf); the persona types its username and
 * password there, and the IdP redirects back to `/authentication/login-callback`.
 */
export async function signInThroughIdp(page: Page, persona: Persona): Promise<void> {
  await startSignIn(page);
  await page.waitForURL(url => url.origin === idpUrl && url.pathname === '/Account/Login', { timeout: 60_000 });

  await page.getByPlaceholder('Username').fill(persona.username);
  await page.getByPlaceholder('Password').fill(password);
  await page.getByRole('button', { name: /^login$/i }).click();

  await finishSignIn(page, persona);
}

/**
 * Sign-in with a saved session (the context's storageState, saved by the setup project): the same redirect, but the
 * IdP recognises its session cookie and sends the browser straight back — no login page, nothing typed.
 *
 * Why not restore MSAL's token cache instead (sessionStorage) and boot already signed in: a signed-in boot runs
 * Program.cs's OrderTypeCatalogLoader.LoadAsync, which calls NeutralOperator's `/api/v/neutral-operator/…/order-types`
 * with a token MSAL gets for NeutralOperator's scope by refresh token. Entra's refresh tokens are multi-resource; the
 * stack's IdP (Duende) answers with a token of the sign-in's scope only (the kernel's — Blazor's MSAL sign-in doesn't
 * send AdditionalScopesToConsent), and NeutralOperator answers 401. Since XD01-568 the app boots anyway (built-in order
 * types and a notice; boot-without-neutral-operator.spec.ts boots that way), but the other specs keep the signed-out boot.
 */
export async function signInWithSavedSession(page: Page, persona: Persona): Promise<void> {
  const loginPages: string[] = [];
  const onRequest = (request: { url(): string }) => {
    const url = new URL(request.url());
    if (url.origin === idpUrl && url.pathname.startsWith('/Account/Login')) loginPages.push(request.url());
  };
  page.on('request', onRequest);
  await startSignIn(page);
  await finishSignIn(page, persona);
  page.off('request', onRequest);
  expect(loginPages, 'the saved session skips the IdP login page').toEqual([]);
}

/** The unauthenticated app's `/login` page; its only button ("Ingresar con Microsoft") starts MSAL's redirect. */
async function startSignIn(page: Page): Promise<void> {
  await page.goto(webUrl);
  await page.waitForURL(`${webUrl}/login`, { timeout: 60_000 });
  await page.getByRole('button', { name: /Microsoft/ }).click();
}

async function finishSignIn(page: Page, persona: Persona): Promise<void> {
  await page.waitForURL(url => url.origin === webUrl && !url.pathname.startsWith('/authentication/'), { timeout: 60_000 });
  await expectSignedIn(page, persona);
}

/** The signed-in shell: the top bar names the persona (the token's `name` claim, MainLayout → TopBar). */
export async function expectSignedIn(page: Page, persona: Persona): Promise<void> {
  await expect(page.locator('.topbar-username')).toHaveText(persona.displayName, { timeout: 60_000 });
}

export const storageStatePath = (persona: Persona) => path.join(authDir, `${persona.username}.json`);

/** Saves the persona's sign-in for the other specs: its cookies — the IdP's session among them — and local storage. */
export async function saveSignIn(page: Page, persona: Persona): Promise<void> {
  await fs.mkdir(authDir, { recursive: true });
  await page.context().storageState({ path: storageStatePath(persona) });
}
