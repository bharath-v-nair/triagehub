import { defineConfig } from '@playwright/test';

// The demo flow (e2e/demo-flow.e2e.ts) and the demo start page (e2e/demo-start.e2e.ts) against a RUNNING stack, not the fake API: no web server is started.
// DEMO_URL: the stack's address (default the local Compose stack). Each device is its own browser context in the spec.
//   npx playwright test -c playwright.demo.config.ts                       (local stack, http://localhost:8080)
//   npx playwright test -c playwright.demo.config.ts demo-start           (the start page only, about a minute)
//   DEMO_URL=https://triagehub-demo.onrender.com npx playwright test -c playwright.demo.config.ts
// DEMO_VIDEO=<file.webm> also records the four devices tiled 2×2 into one video (a backup of the live demo).
export default defineConfig({
  testDir: 'e2e',
  testMatch: /[\\/](demo-(flow|start)|offline-chaos)\.e2e\.ts$/,
  reporter: 'line',
  workers: 1,
  retries: 0,
  timeout: 6 * 60_000,
  outputDir: 'test-results/demo-flow',
  use: { baseURL: process.env['DEMO_URL'] ?? 'http://localhost:8080', trace: 'retain-on-failure' },
});
