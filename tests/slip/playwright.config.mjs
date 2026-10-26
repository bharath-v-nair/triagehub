import { defineConfig } from '@playwright/test';

export default defineConfig({
  testDir: 'e2e',
  reporter: 'line',
  // Snapshots are the layout facts that do not depend on installed fonts (page size and page count), the same on every machine.
  snapshotPathTemplate: '{testDir}/__snapshots__/{arg}{ext}',
});
