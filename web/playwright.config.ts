import { defineConfig } from '@playwright/test';

// Screens against a faked API (e2e/fake-api.ts), at the nurse tablet and the registration desk sizes (design brief).
export default defineConfig({
  testDir: 'e2e',
  testMatch: '**/*.e2e.ts',
  reporter: 'line',
  fullyParallel: true,
  use: { baseURL: 'http://127.0.0.1:4300', trace: 'retain-on-failure' },
  projects: [
    { name: 'tablet', use: { viewport: { width: 1280, height: 800 }, hasTouch: true } },
    { name: 'desk', use: { viewport: { width: 1366, height: 768 } } },
  ],
  webServer: {
    command: 'npx ng serve --host 127.0.0.1 --port 4300',
    url: 'http://127.0.0.1:4300',
    reuseExistingServer: !process.env['CI'],
    timeout: 180_000,
  },
});
