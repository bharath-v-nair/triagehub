import { defineConfig } from '@playwright/test';

// Screens against a faked API (e2e/fake-api.ts), at the nurse tablet and the registration desk sizes, and the doctor's
// workstation browser viewports for S5, S6 and the staff wall board (wb-) (design brief, ADR 0017: 1536×864 and 1280×720), plus a 1080p TV for S6.
// Anchored to the file name: the checkout path itself may contain "s5-".
const WORKSTATION = /[\\/](s[56]|wb)-[^\\/]*\.e2e\.ts$/;
const DISPLAY = /[\\/](s6|wb)-[^\\/]*\.e2e\.ts$/;
// Layout integrity sets its own widths (1280, 1440, 1920), so it runs once.
// The demo flow and the demo start page run against a real stack with its own config (playwright.demo.config.ts), not the fake API.
const DEMO = /[\\/](demo-(flow|start)|offline-chaos)\.e2e\.ts$/;
const LAYOUT = /[\\/]layout\.e2e\.ts$/;
// E2E_PORT: a second checkout (another worktree) may already serve 4300; reuseExistingServer would then test its app.
const PORT = Number(process.env['E2E_PORT'] ?? 4300);

// Central screens (S7 live ops, S8 overview) run on laptops; S8 also on a phone (users-and-screens §1).
const CENTRAL = /[\\/]s[78]-[^\\/]*\.e2e\.ts$/;
const PHONE = /[\\/]s8-[^\\/]*\.e2e\.ts$/;
export default defineConfig({
  testDir: 'e2e',
  testMatch: '**/*.e2e.ts',
  reporter: 'line',
  fullyParallel: true,
  use: { baseURL: `http://127.0.0.1:${PORT}`, trace: 'retain-on-failure' },
  projects: [
    {
      name: 'tablet',
      testIgnore: [WORKSTATION, LAYOUT, CENTRAL, DEMO],
      use: { viewport: { width: 1280, height: 800 }, hasTouch: true },
    },
    {
      name: 'desk',
      testIgnore: [WORKSTATION, LAYOUT, DEMO],
      use: { viewport: { width: 1366, height: 768 } },
    },
    { name: 'layout', testMatch: LAYOUT },
    { name: 'laptop-1440', testMatch: CENTRAL, use: { viewport: { width: 1440, height: 900 } } },
    {
      name: 'phone',
      testMatch: PHONE,
      use: { viewport: { width: 390, height: 844 }, hasTouch: true, isMobile: true },
    },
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
    command: `npx ng serve --host 127.0.0.1 --port ${PORT}`,
    url: `http://127.0.0.1:${PORT}`,
    reuseExistingServer: !process.env['CI'],
    timeout: 180_000,
  },
});
