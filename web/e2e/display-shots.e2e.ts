import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub } from './fake-api';

/**
 * Review screenshots of the S6 waiting-room display (design review before merge): a busy room with paging, a quiet one,
 * nobody waiting, not live, unpaired and unavailable, at the 1080p TV and two laptop sizes. Runs only with SCREENSHOTS=1,
 * once (desk project), and sets its own viewports. SHOTS_DIR overrides the output folder.
 *   SCREENSHOTS=1 npx playwright test display-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const DIR = process.env['SHOTS_DIR'] ?? 'docs/screenshots';
const SIZES = [
  [1920, 1080],
  [1470, 956],
  [1280, 800],
] as const;

interface Display {
  feedVersion: number;
  queues: object[];
  withDoctor: string[];
}
const BUSY: Display = {
  feedVersion: 40,
  queues: [
    { zone: null, tokens: ['053', '055', '058', '061', 'D1-07', 'D1-08', '063'] },
    { zone: 'yellow', tokens: ['038', '046', '049', '052', '056', '059', '062', '064'] },
    { zone: 'green', tokens: ['037', '040', '042', '045', '048', '051', '054', '057', '060'] },
  ],
  withDoctor: ['029', '031', '033', '035', '036', '039', '043', '044'],
};
const QUIET: Display = {
  feedVersion: 40,
  queues: [
    { zone: null, tokens: ['053', 'D1-07'] },
    { zone: 'yellow', tokens: ['038', '046', '049'] },
    { zone: 'green', tokens: ['037', '040', '042', '045'] },
  ],
  withDoctor: ['029', '031', '033'],
};
const EMPTY: Display = { feedVersion: 40, queues: [], withDoctor: ['029'] };

function displayApi(display: Display): FakeApi {
  const api = new FakeApi({
    staffId: '',
    displayName: '',
    roles: [],
    siteId: randomUUID(),
    deviceKind: 'display',
    idleHideSeconds: 0,
    shiftExpiresAt: new Date(Date.now() + 12 * 3600_000).toISOString(),
    // A DEMO_MODE deployment: the screen carries the Synthetic tag.
    demo: true,
  } as never);
  api.signedIn = api.account;
  api.feedVersion = display.feedVersion;
  api.display = display as never;
  return api;
}

async function open(page: Page, api: FakeApi, hub = new FakeHub()) {
  await api.attach(page);
  await hub.attach(page, api);
  const checked = page.waitForResponse('**/api/v1/session');
  await page.goto('/signin');
  await checked;
  await expect(async () => {
    await page.goto('/display');
    await expect(page).toHaveURL(/\/display$/, { timeout: 500 });
  }).toPass();
  return hub;
}

async function shoot(
  page: Page,
  name: string,
  sizes: readonly (readonly [number, number])[] = SIZES,
) {
  for (const [width, height] of sizes) {
    await page.setViewportSize({ width, height });
    await page.waitForTimeout(250);
    await page.screenshot({ path: `${DIR}/s6-${name}-${width}x${height}.png` });
  }
}

test('S6 review screenshots', async ({ page }) => {
  test.setTimeout(120_000);
  for (const [name, data] of [
    ['busy', BUSY],
    ['quiet', QUIET],
    ['empty', EMPTY],
  ] as const) {
    await open(page, displayApi(data));
    await expect(page.getByRole('region', { name: 'With doctor', exact: true })).toBeVisible();
    await shoot(page, name, name === 'busy' ? SIZES : SIZES.slice(0, 1));
  }

  const api = displayApi(QUIET);
  const hub = await open(page, api);
  await expect.poll(() => hub.connected).toBe(1);
  for (const k of ['POST /hubs/live/negotiate', 'GET /display/changes'])
    api.answers.set(k, () => ({ status: 0 }));
  hub.drop();
  await expect(page.getByRole('status').filter({ hasText: 'Not live' })).toBeVisible({
    timeout: 5_000,
  });
  await shoot(page, 'not-live');

  for (const [name, status] of [
    ['unpaired', 403],
    ['unavailable', 503],
  ] as const) {
    const failing = displayApi(QUIET);
    failing.answers.set('GET /display', () => ({ status, body: { status } }));
    await failing.attach(page);
    await page.goto('/display');
    await page.waitForTimeout(800);
    await shoot(page, name, SIZES.slice(0, 1));
  }
});
