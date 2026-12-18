import path from 'node:path';
import { defineConfig, devices } from '@playwright/test';
import { artifactsDir, expectTimeoutMs, mapRenderMode, testTimeoutMs, webUrl } from './support/env';

/**
 * XD01-532: the web end-to-end suite (docs/testing/integration-testing-strategy.md, Layer 5) against the isolated Compose
 * test stack — scripts/test-e2e.sh --suite playwright. Specs live under specs/<surface>/; each surface is a project of
 * its own (today `web`: the Blazor WebAssembly client in MapLibre mode), with its sign-ins made once by its setup project.
 *
 * Everything it writes goes under TestResults/e2e/ (git-ignored): the HTML report (playwright-report/), and per failed
 * test its Trace Viewer bundle (trace.zip), screenshot and video (test-results/).
 *
 * Render modes (XD01-691): the stack's web client draws in MapLibre unless `scripts/test-e2e.sh --map-render-mode Leaflet|
 * Canvas` (E2E_MAP_RENDER_MODE) starts it in one of Leaflet's modes; then the `web-leaflet` project runs
 * specs/web-leaflet/ instead of the MapLibre specs of `web` (both sign in through the same setup project).
 *
 * Timeouts (XD01-570, support/env.ts): every map and tile expectation waits up to E2E_MAP_TIMEOUT_MS (90 s, 180 s with CI
 * set) through support/wait.ts' pollUntil — a step per wait, its duration a `map-wait` annotation, a timeout reported with
 * the elapsed time, the last values seen and the map's state; a test may take E2E_TEST_TIMEOUT_MS (default five map
 * timeouts, at least 180 s); any other expectation Playwright's 30 s (60 s with CI set).
 */
export default defineConfig({
  testDir: './specs',
  outputDir: path.join(artifactsDir, 'test-results'),
  fullyParallel: false,
  workers: 1,
  forbidOnly: !!process.env.CI,
  retries: 0,
  timeout: testTimeoutMs,
  expect: { timeout: expectTimeoutMs },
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
    ...(mapRenderMode === 'MapLibre' ? [{
      name: 'web',
      testMatch: /web\/.*\.spec\.ts$/,
      dependencies: ['web-setup'],
      use: {
        ...devices['Desktop Chrome'],
        viewport: { width: 1440, height: 900 },
        // MapLibre GL needs WebGL: headless Chromium draws it with SwiftShader (software), here and on a GPU-less CI.
        launchOptions: { args: ['--use-angle=swiftshader', '--enable-unsafe-swiftshader', '--ignore-gpu-blocklist'] },
      },
    }] : [{
      name: 'web-leaflet',
      testMatch: /web-leaflet\/.*\.spec\.ts$/,
      dependencies: ['web-setup'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } },
    }]),
  ],
});
