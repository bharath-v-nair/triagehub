import { type Page, test } from '@playwright/test';
import { TEST_PASSWORD, fakeApiFor } from './fake-api';
import { department, openWall, wall, wallApi } from './wall-board-data';
import { ago, inMin, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * Review screenshots of the staff wall board (1080p TV) and sign-in (S1) for design review before merge. Runs only with
 * SCREENSHOTS=1, once (desk project), and sets its own viewports.
 *   SCREENSHOTS=1 npx playwright test wall-signin-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const shot = (page: Page, name: string) =>
  page.screenshot({ path: `docs/screenshots/${name}.png` });

/** A busy shift: the morning department plus a queue long enough to overflow a zone. */
const busy = () => [
  ...department(),
  ...['066', '067', '068', '069', '070', '071'].map((token, i) =>
    wall({ token, zone: 'green', arrivedAt: ago(5 + i * 7) }),
  ),
  wall({
    token: '072',
    zone: 'yellow',
    arrivedAt: ago(33),
    timerState: 'overdue',
    nextRetriageDueAt: inMin(-9),
  }),
  wall({ token: '073', zone: 'red', arrivedAt: ago(3) }),
];

test('wall board at 1920×1080: live, busy, stale', async ({ page }) => {
  await page.setViewportSize({ width: 1920, height: 1080 });
  const api = wallApi();
  await openWall(page, api);
  await page.getByTestId('live').waitFor();
  await shot(page, 'wall-live');

  const busyApi = wallApi(busy());
  const hub = await openWall(page, busyApi);
  await page.getByTestId('live').waitFor();
  await shot(page, 'wall-busy');

  busyApi.answers.set('GET /wall-board', () => ({ status: 0 }));
  hub.push('wallChanged', { version: 99 });
  await page.getByRole('alert').waitFor();
  await shot(page, 'wall-stale');
});

for (const [w, h] of [
  [1470, 956],
  [1280, 800],
  [800, 1280],
] as const) {
  test(`sign-in at ${w}×${h}`, async ({ page }) => {
    await page.setViewportSize({ width: w, height: h });
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('GET /pulse', () => ({
      status: 200,
      body: {
        waiting: 3,
        red: 2,
        yellow: 5,
        green: 8,
        longest: { waiting: 12, red: 6, yellow: 41, green: null },
      },
    }));
    await page.goto('/signin');
    await page.getByRole('banner').getByRole('listitem').first().waitFor();
    await shot(page, `signin-${w}x${h}`);
    await page.getByLabel('Username').fill('asha.r');
    await page.getByLabel('Password', { exact: true }).fill(TEST_PASSWORD);
    await page.getByRole('button', { name: 'Continue' }).click();
    await page.waitForTimeout(600);
    await shot(page, `signin-pin-${w}x${h}`);
  });
}
