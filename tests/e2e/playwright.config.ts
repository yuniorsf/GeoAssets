import path from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { artifactsDir, webUrl } from './support/env';

/**
 * XD01-532: the web end-to-end suite (docs/testing/integration-testing-strategy.md, Layer 5) against the isolated Compose
 * test stack — scripts/test-e2e.sh --suite playwright. Specs live under specs/<surface>/; each surface is a project of
 * its own (today `web`: the Blazor WebAssembly client in MapLibre mode), with its sign-ins made once by its setup project.
 *
 * Everything it writes goes under TestResults/e2e/ (git-ignored): the HTML report (playwright-report/), and per failed
 * test its Trace Viewer bundle (trace.zip), screenshot and video (test-results/).
 */
export default defineConfig({
  testDir: './specs',
  outputDir: path.join(artifactsDir, 'test-results'),
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: 120_000,
  expect: { timeout: 30_000 },
  reporter: [
    ['list'],
    ['html', { outputFolder: path.join(artifactsDir, 'playwright-report'), open: 'never' }],
  ],
  use: {
    baseURL: webUrl,
    locale: 'en-US',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    video: 'retain-on-failure',
    // The IdP's certificate comes from the stack's throwaway CA (TestResults/e2e/idp-ca.crt).
    ignoreHTTPSErrors: true,
    viewport: { width: 1440, height: 900 },
  },
  projects: [
    {
      name: 'web-setup',
      testMatch: /web\/.*\.setup\.ts$/,
      use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } },
    },
    {
      name: 'web',
      testMatch: /web\/.*\.spec\.ts$/,
      dependencies: ['web-setup'],
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1440, height: 900 },
        // MapLibre GL needs WebGL: headless Chromium draws it with SwiftShader (software), here and on a GPU-less CI.
        launchOptions: { args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist'] },
      },
    },
  ],
});
