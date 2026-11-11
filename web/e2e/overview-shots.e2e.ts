import { type Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { FakeApi, FakeHub, sessionFor } from './fake-api';

/**
 * Review screenshots of S8, the seven-site overview (design review before merge), at the 14" laptop (1470×956), a
 * 1280×800 laptop and a phone (390×844), plus a failed refresh. Runs only with SCREENSHOTS=1, once (desk project), and
 * sets its own viewports. SHOTS_DIR overrides the output folder.
 *   SCREENSHOTS=1 npx playwright test overview-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const DIR = process.env['SHOTS_DIR'] ?? 'docs/screenshots';
const OVERVIEW = JSON.parse(readFileSync(resolve(__dirname, 's8-overview.json'), 'utf8'));
const SIZES = [
  [1470, 956],
  [1280, 800],
  [390, 844],
] as const;

async function shoot(
  page: Page,
  name: string,
  sizes: readonly (readonly [number, number])[] = SIZES,
) {
  for (const [width, height] of sizes) {
    await page.setViewportSize({ width, height });
    await page.waitForTimeout(300);
    await page.screenshot({ path: `${DIR}/s8-${name}-${width}x${height}.png` });
    await page.screenshot({
      path: `${DIR}/s8-${name}-${width}x${height}-full.png`,
      fullPage: true,
    });
  }
}

test('S8 review screenshots', async ({ page }) => {
  test.setTimeout(120_000);
  const api = new FakeApi({ ...sessionFor('Coordinator', 'Leela M'), deviceKind: 'laptop' });
  api.signedIn = api.account;
  let fail = false;
  api.answers.set('GET /overview/sites', () =>
    fail ? { status: 503, body: { status: 503 } } : { status: 200, body: OVERVIEW },
  );
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  await expect(page).toHaveURL(/\/overview$/);
  await expect(page.getByText('S01').first()).toBeVisible();
  await shoot(page, 'overview');

  fail = true;
  await page.setViewportSize({ width: 1470, height: 956 });
  await page.reload();
  await page.waitForTimeout(1500);
  await shoot(page, 'error', SIZES.slice(0, 1));
});
