import { type Page, expect, test } from '@playwright/test';
import { ago, department, openWall, wall, wallApi } from './wall-board-data';

/**
 * ADR 0024 on the staff wall board: arrivals open over 24 h, very long waits, untriaged waits and an earlier day's token never
 * make the TV unusable or hide a real patient. Set at the TV sizes it runs on (1080p and 4K); screenshots with SCREENSHOTS=1.
 */
const DAY = 24 * 60;
const group = (page: Page, name: string) => page.getByRole('region', { name, exact: true });
const tileOf = (page: Page, token: RegExp) =>
  page.getByTestId('tile').filter({ has: page.locator('.tok', { hasText: token }) });
const istDate = (min: number) =>
  new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Kolkata',
    day: 'numeric',
    month: 'short',
  }).format(Date.now() - min * 60_000);
const fits = (page: Page) =>
  page.evaluate(
    () =>
      document.documentElement.scrollWidth <= innerWidth &&
      document.documentElement.scrollHeight <= innerHeight,
  );

/** The demo that broke the TV: 41 arrivals from a load 26 days ago, never given a disposition, one of them Red. */
const flooded = () => [
  ...department(),
  ...Array.from({ length: 41 }, (_, i) =>
    wall({
      zone: i % 3 ? 'yellow' : 'green',
      arrivedAt: ago(26 * DAY + 40 + i),
      timerState: 'overdue',
      nextRetriageDueAt: ago(37899),
    }),
  ),
  wall({ token: '101', zone: 'red', arrivedAt: ago(26 * DAY + 32) }),
  wall({ token: '101', zone: 'green', arrivedAt: ago(5) }),
  wall({ token: '118', zone: null, stage: 'registered', arrivedAt: ago(118) }),
];

for (const [w, h] of [
  [1920, 1080],
  [3840, 2160],
] as const) {
  test.describe(`Wall board with arrivals open over 24 h (ADR 0024, ${w}×${h})`, () => {
    test.beforeEach(async ({ page }) => {
      test.skip(test.info().project.name !== 'tv-1920', 'sets its own TV size');
      await page.setViewportSize({ width: w, height: h });
    });

    test('they are one line, not tiles; the count, "too many" and "Needs doctor now" leave them out', async ({
      page,
    }) => {
      const items = flooded();
      await openWall(page, wallApi(items));

      await expect(page.getByTestId('stuck')).toHaveText(
        '41 open over 24 h · nurse in charge: check who has left',
      );
      await expect(page.getByTestId('census')).toHaveText(`${items.length - 41} in department`);
      await expect(page.getByTestId('overfull')).toHaveCount(0);
      await expect(page.getByTestId('more')).toHaveCount(0);
      await expect(page.getByTestId('tile')).toHaveCount(items.length - 41);
      // Fail safe: the Red open 26 days stays a tile, says so, and is still "not seen" in Needs doctor now.
      const red = tileOf(page, new RegExp(`^101\\s*${istDate(26 * DAY + 32)}$`));
      await expect(red).toContainText('open 26 d · check');
      await expect(red).toContainText('26 d over');
      await expect(group(page, 'Red').getByTestId('tile')).toHaveCount(3);
      await expect(page.getByTestId('need').filter({ hasText: 'not seen' })).toContainText(
        `101 · ${istDate(26 * DAY + 32)}`,
      );
      // Today's 101 is a different patient and shows no date.
      await expect(tileOf(page, /^101$/)).toHaveCount(1);
      // No wait or lateness in thousands of minutes anywhere.
      expect(await page.locator('.wall').innerText()).not.toMatch(/\d{4,}\s*min/);
      expect(await fits(page)).toBe(true);
      if (process.env['SCREENSHOTS'])
        await page.screenshot({ path: `docs/screenshots/wall-stuck-${w}x${h}.png` });
    });

    test('an untriaged patient after 10 min is violet "Triage overdue", never behind "+N more"', async ({
      page,
    }) => {
      const fresh = Array.from({ length: 60 }, () =>
        wall({ zone: null, stage: 'registered', arrivedAt: ago(2) }),
      );
      await openWall(
        page,
        wallApi([
          ...department(),
          ...fresh,
          wall({ token: '118', zone: null, stage: 'registered', arrivedAt: ago(118) }),
        ]),
      );

      await expect(group(page, 'Not triaged').getByTestId('more')).toBeVisible();
      const late = tileOf(page, /^118$/);
      await expect(late).toBeVisible();
      await expect(late.locator('.pill').first()).toHaveText('Triage overdue 108 min');
      await expect(late.locator('.pill').first()).toHaveAttribute('data-tone', 'critical');
      await expect(group(page, 'Not triaged')).toContainText('target 10 min');
      expect(await fits(page)).toBe(true);
    });
  });
}
