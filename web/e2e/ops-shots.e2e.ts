import { type Page, expect, test } from '@playwright/test';
import { signIn } from './fake-api';
import { admin, minutes, noise, stuckDevice } from './ops-data';

/**
 * Review screenshots of S7 live ops (design review before merge): all clear, an N33 device alert, a slow and erroring
 * hour, and a failed load, at the 14" laptop (1470×956) and a 1280×800 laptop. Runs only with SCREENSHOTS=1, once (desk
 * project), and sets its own viewports. SHOTS_DIR overrides the output folder.
 *   SCREENSHOTS=1 npx playwright test ops-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const DIR = process.env['SHOTS_DIR'] ?? 'docs/screenshots';
const SIZES = [
  [1470, 956],
  [1280, 800],
] as const;

async function shoot(page: Page, name: string) {
  for (const [width, height] of SIZES) {
    await page.setViewportSize({ width, height });
    await page.waitForTimeout(300);
    await page.screenshot({ path: `${DIR}/s7-${name}-${width}x${height}.png` });
    await page.screenshot({
      path: `${DIR}/s7-${name}-${width}x${height}-full.png`,
      fullPage: true,
    });
  }
}

test('S7 review screenshots', async ({ page }) => {
  test.setTimeout(120_000);
  const fake = await admin(page);
  await signIn(page);
  await expect(page.getByRole('heading', { name: 'All clear' })).toBeVisible();
  await shoot(page, 'all-clear');

  stuckDevice(fake, {
    writeP95Ms: 342,
    errors15m: 6,
    rulesMismatches24h: 1,
    health: {
      database: 'ok',
      liveUpdates: { status: 'lagging', oldestPendingSeconds: 40, deadLetters: 0 },
      auditLog: { status: 'ok', checkedAt: '2026-12-10T21:00:00Z' },
    },
    minutes: minutes((i) => Math.round(55 + 30 * noise(i, 3) + (i > 48 ? 70 : 0))).map((m, i) => ({
      ...m,
      errors: [12, 37, 52, 55].includes(i) ? 2 : 0,
      writeP95Ms: i > 50 ? 330 + i : m.writeP95Ms,
    })),
  });
  await page.reload();
  await expect(page.getByRole('list', { name: 'Devices that need action' })).toBeVisible();
  await shoot(page, 'alert');

  fake.answers.set('GET /ops/summary', () => ({
    status: 500,
    body: { status: 500, code: 'boom' },
  }));
  await page.reload();
  await expect(page.getByText('The ops figures did not load')).toBeVisible();
  await shoot(page, 'error');
});
