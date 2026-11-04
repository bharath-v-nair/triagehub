import { defineConfig } from '@playwright/test';

// Screens against a faked API (e2e/fake-api.ts), at the nurse tablet and the registration desk sizes, and the doctor's
// workstation browser viewports for S5 and S6 (design brief, ADR 0017: 1536×864 and 1280×720), plus a 1080p TV for S6.
// Anchored to the file name: the checkout path itself may contain "s5-".
const WORKSTATION = /[\\/]s[56]-[^\\/]*\.e2e\.ts$/;
const DISPLAY = /[\\/]s6-[^\\/]*\.e2e\.ts$/;
// Layout integrity sets its own widths (1280, 1440, 1920), so it runs once.
const LAYOUT = /[\\/]layout\.e2e\.ts$/;
export default defineConfig({
  testDir: 'e2e',
  testMatch: '**/*.e2e.ts',
  reporter: 'line',
  fullyParallel: true,
  use: { baseURL: 'http://127.0.0.1:4300', trace: 'retain-on-failure' },
  projects: [
    {
      name: 'tablet',
      testIgnore: [WORKSTATION, LAYOUT],
      use: { viewport: { width: 1280, height: 800 }, hasTouch: true },
    },
    {
      name: 'desk',
      testIgnore: [WORKSTATION, LAYOUT],
      use: { viewport: { width: 1366, height: 768 } },
    },
    { name: 'layout', testMatch: LAYOUT },
    {
      name: 'workstation-1536',
      testMatch: WORKSTATION,
      use: { viewport: { width: 1536, height: 864 } },
    },
    {
      name: 'workstation-1280',
      testMatch: WORKSTATION,
      use: { viewport: { width: 1280, height: 720 } },
    },
    { name: 'tv-1920', testMatch: DISPLAY, use: { viewport: { width: 1920, height: 1080 } } },
  ],
  webServer: {
    command: 'npx ng serve --host 127.0.0.1 --port 4300',
    url: 'http://127.0.0.1:4300',
    reuseExistingServer: !process.env['CI'],
    timeout: 180_000,
  },
});
