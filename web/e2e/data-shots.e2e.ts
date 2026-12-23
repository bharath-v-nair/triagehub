import { type Page, expect, test } from '@playwright/test';
import { askQuestion, draft, openData } from './data-fixtures';

/**
 * Review screenshots of "Ask the pilot data" (ADR 0032), laptop and tablet, light and dark. Runs only with SCREENSHOTS=1.
 *   SCREENSHOTS=1 SHOTS_DIR=<folder> npx playwright test data-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const DIR = process.env['SHOTS_DIR'] ?? 'docs/screenshots';

for (const [size, role, device, width, height] of [
  ['laptop', 'Admin', 'laptop', 1440, 900],
  ['tablet', 'Doctor', 'tablet', 1280, 800],
  ['tablet-portrait', 'Doctor', 'tablet', 800, 1280],
] as const) {
  for (const theme of ['light', 'dark'] as const) {
    test(`${size} ${theme}`, async ({ page }) => {
      await page.setViewportSize({ width, height });
      await page.emulateMedia({ colorScheme: theme, reducedMotion: 'reduce' });
      const api = await openData(page, role, device);
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        theme === 'dark',
      );
      const shoot = (p: Page, name: string) =>
        p.screenshot({ path: `${DIR}/data-${name}-${size}-${theme}.png` });
      await shoot(page, '1-start');
      await askQuestion(page);
      await expect(page.getByText('Not run yet')).toBeVisible();
      await shoot(page, '2-query');
      await page.getByRole('button', { name: 'Run this query' }).click();
      await expect(page.getByRole('table')).toBeVisible();
      await page.getByRole('button', { name: 'Show report' }).click();
      await expect(page.getByText('2,843')).toBeVisible();
      await shoot(page, '3-result');
      await page.locator('th-data-screen').evaluate((e) => (e.scrollTop = e.scrollHeight));
      await shoot(page, '4-result-end');
      api.answers.set('POST /ai/data/ask', () => ({
        status: 200,
        body: draft({
          outcome: 'over_budget',
          sql: null,
          explanation: null,
          message: "The data assistant has reached today's limit. The weekly report still works.",
        }),
      }));
      await askQuestion(page);
      await expect(page.locator('[data-message]')).toBeVisible();
      await shoot(page, '5-message');
    });
  }
}
