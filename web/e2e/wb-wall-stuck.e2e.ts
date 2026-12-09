import { type Page, expect, test } from '@playwright/test';
import { ago, department, openWall, wall, wallApi } from './wall-board-data';

/**
 * ADR 0024 on the staff wall board: arrivals open over 24 h, very long waits, untriaged waits and an earlier day's token never
 * make the TV unusable or hide a real patient. Set at the TV sizes it runs on (1080p and 4K); screenshots with SCREENSHOTS=1.
 */
const DAY = 24 * 60;
const group = (page: Page, name: string) => page.getByRole('region', { name, exact: true });
/** The tile whose token reads exactly `token` (an earlier day's token carries its date: "981 13 Nov"). */
const tileOf = (page: Page, token: string) =>
  page.getByTestId('tile').filter({
    has: page.locator('.tok', { hasText: new RegExp(`^\\s*${token.replace(/ /g, '\\s*')}\\s*$`) }),
  });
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
  wall({ token: '981', zone: 'red', arrivedAt: ago(26 * DAY + 32) }),
  wall({ token: '981', zone: 'red', stage: 'seen', withDoctor: 'Dr Priya V', arrivedAt: ago(5) }),
  wall({ token: '988', zone: null, stage: 'registered', arrivedAt: ago(118) }),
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
        '41 more open over 24 h, not counted · nurse in charge: check who has left',
      );
      await expect(page.getByTestId('census')).toHaveText(`${items.length - 41} in department`);
      await expect(page.getByTestId('overfull')).toHaveCount(0);
      // Quiet tiles may sit behind "+N more" (the board's rule); none that needs action does.
      await expect(page.locator('[data-testid="more"][data-action]')).toHaveCount(0);
      const counted = await page.getByTestId('group-count').allInnerTexts();
      // The groups hold everyone else but the "no signs of life" arrival, pinned above them (ADR 0019 §12).
      expect(counted.reduce((a, b) => a + Number(b), 0)).toBe(items.length - 41 - 1);
      // Fail safe: the Red open 26 days stays a tile, says so, and is still "not seen" in Needs doctor now.
      const red = tileOf(page, `981 ${istDate(26 * DAY + 32)}`);
      await expect(red).toContainText('open 26 d · check');
      await expect(red).toContainText('26 d over');
      await expect(group(page, 'Red').getByTestId('tile')).toHaveCount(4);
      await expect(page.getByTestId('need').filter({ hasText: 'not seen' })).toContainText(
        new RegExp(`981\\s*${istDate(26 * DAY + 32)}`),
      );
      // Today's 981 is a different patient and shows no date.
      await expect(tileOf(page, '981')).toHaveCount(1);
      // No wait or lateness in thousands of minutes anywhere.
      expect(await page.locator('.wall').innerText()).not.toMatch(/\d{4,}\s*min/);
      expect(await fits(page)).toBe(true);
      if (process.env['SCREENSHOTS'])
        await page.screenshot({ path: `docs/screenshots/wall-stuck-${w}x${h}.png` });
    });

    test('an untriaged patient after 10 min is violet "Triage overdue", never behind "+N more"', async ({
      page,
    }) => {
      const fresh = Array.from({ length: 120 }, () =>
        wall({ zone: null, stage: 'registered', arrivedAt: ago(2) }),
      );
      await openWall(
        page,
        wallApi([
          ...department(),
          ...fresh,
          wall({ token: '988', zone: null, stage: 'registered', arrivedAt: ago(118) }),
        ]),
      );

      await expect(group(page, 'Not triaged').getByTestId('more')).toBeVisible();
      const late = tileOf(page, '988');
      await expect(late).toBeVisible();
      await expect(late.locator('.pill').first()).toHaveText('Triage overdue 108 min');
      await expect(late.locator('.pill').first()).toHaveAttribute('data-tone', 'critical');
      await expect(group(page, 'Not triaged')).toContainText('1 over target');
      expect(await fits(page)).toBe(true);
    });
  });
}
