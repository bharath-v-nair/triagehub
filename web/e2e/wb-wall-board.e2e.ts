import { type Page, expect, test } from '@playwright/test';
import { ago, department, openWall, wall, wallApi } from './wall-board-data';

const group = (page: Page, name: string) => page.getByRole('region', { name, exact: true });
const tile = (page: Page, token: string) =>
  page.getByTestId('tile').filter({ has: page.getByText(token, { exact: true }) });

test.describe('Staff wall board (ADR 0019 §10)', () => {
  test('needs doctor now first, then every zone with tokens, waits and status, and no staff chrome', async ({
    page,
  }) => {
    const api = wallApi();
    await openWall(page, api);

    await expect(page.getByTestId('need')).toHaveText([
      /061\s*No signs of life · doctor now/,
      /058\s*Rules say Red/,
      /052\s*Red\s*not seen/,
    ]);
    await expect(group(page, 'Not triaged').getByTestId('tile')).toHaveCount(2);
    await expect(group(page, 'Red').getByTestId('tile')).toHaveCount(2);
    // Rules more urgent sort first in their group (ADR 0019 §5); seen last.
    await expect(group(page, 'Green').getByTestId('tile').first()).toContainText('058');
    await expect(group(page, 'Green').getByTestId('tile').last()).toContainText('040');
    await expect(group(page, 'Yellow')).toContainText('1 over target');
    await expect(tile(page, '052')).toContainText('Red not seen');
    await expect(tile(page, '047')).toContainText('re-triage late 4 min');
    await expect(tile(page, '041')).toContainText('18 min over target');
    await expect(tile(page, '049')).toContainText('re-triage in 3 min');
    await expect(tile(page, '044')).toContainText('With Dr Anil K');
    await expect(page.getByTestId('live')).toHaveText('Live');
    // A paired TV: no staff header, no sign-in, no lock.
    await expect(page.getByRole('button', { name: 'Lock / Switch user' })).toHaveCount(0);
    const fits = await page.evaluate(
      () =>
        document.documentElement.scrollWidth <= innerWidth &&
        document.documentElement.scrollHeight <= innerHeight,
    );
    expect(fits).toBe(true);
    // Wall board endpoints only: it never asks for the staff board, names or the staff feed.
    const paths = api.received.map((r) => `${r.method} ${r.path}`);
    expect(
      paths.filter(
        (p) => !/^(GET \/session|GET \/wall-board|POST \/hubs\/live\/negotiate)$/.test(p),
      ),
    ).toEqual([]);
  });

  test('a hub nudge reads the board again: a new token is up within 2 s', async ({ page }) => {
    const api = wallApi();
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');

    api.wallBoard = [...department(), wall({ token: '065', zone: null, stage: 'registered' })];
    api.feedVersion = 41;
    hub.push('wallChanged', { version: 41 });

    await expect(tile(page, '065')).toBeVisible({ timeout: 2_000 });
  });

  test('when it cannot read the board it greys out and says since when, never passing as current', async ({
    page,
  }) => {
    const api = wallApi();
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');

    api.answers.set('GET /wall-board', () => ({ status: 0 }));
    hub.push('wallChanged', { version: 99 });

    await expect(page.getByRole('alert')).toContainText('Not live · board as of');
    await expect(page.getByRole('alert')).toContainText('check the Red area in person');
    await expect(page.getByTestId('live')).toContainText('Not live');
    await expect(page.getByTestId('clock')).toHaveCount(0);
    await expect(tile(page, '052')).toBeVisible();
  });

  test('an unpaired TV shows a pairing code, then its board once an admin has typed it', async ({
    page,
  }) => {
    const api = wallApi(null);
    await openWall(page, api);

    await expect(page.getByTestId('pairing-code')).toHaveText('482 913');
    expect(api.sent('POST', '/display/pairing')[0]?.body).toEqual({ kind: 'wall_board' });
    api.wallPairingBound = true;

    await expect(group(page, 'Red')).toBeVisible({ timeout: 8_000 });
    await expect(group(page, 'Red')).toContainText('None');
  });

  test('a revoked TV shows a new pairing code instead of the old board', async ({ page }) => {
    const api = wallApi();
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');

    api.wallBoard = null;
    hub.push('wallChanged', { version: 99 });

    await expect(page.getByTestId('pairing-code')).toHaveText('482 913');
    expect(api.sent('POST', '/display/pairing')).toHaveLength(1);
  });

  test('another device (the waiting-room display) that opens /wall says so and is never paired from there', async ({
    page,
  }) => {
    const api = wallApi(null);
    api.answers.set('GET /wall-board', () => ({ status: 403, body: { code: 'wall_board_only' } }));
    await openWall(page, api);

    await expect(page.getByText('This screen is not the staff wall board')).toBeVisible();
    await page.waitForTimeout(3_500); // one pairing poll period
    expect(api.sent('POST', '/display/pairing')).toEqual([]);
  });

  test('a signed-in staff browser that opens /wall is never paired and never shows a code', async ({
    page,
  }) => {
    const api = wallApi(null);
    api.signedIn = api.account;
    api.answers.set('GET /wall-board', () => ({ status: 403, body: { code: 'wall_board_only' } }));
    await openWall(page, api);

    await page.waitForTimeout(3_500); // one pairing poll period
    await expect(page.getByTestId('pairing-code')).toHaveCount(0);
    expect(api.sent('POST', '/display/pairing')).toEqual([]);
  });

  test('a full department: smaller tiles, every Red and every patient who needs action still on the wall', async ({
    page,
  }) => {
    const many = [
      ...department(),
      ...Array.from({ length: 6 }, () => wall({ zone: 'red', arrivedAt: ago(3) })),
      ...Array.from({ length: 30 }, () => wall({ zone: 'green', arrivedAt: ago(15) })),
      ...Array.from({ length: 20 }, () => wall({ zone: 'yellow', arrivedAt: ago(10) })),
    ];
    await openWall(page, wallApi(many));

    await expect(group(page, 'Red').getByTestId('tile')).toHaveCount(8);
    await expect(group(page, 'Green').getByTestId('more')).toContainText('more · none late');
    await expect(tile(page, '038')).toBeVisible();
    await expect(tile(page, '041')).toBeVisible();
    const fits = await page.evaluate(
      () =>
        document.documentElement.scrollWidth <= innerWidth &&
        document.documentElement.scrollHeight <= innerHeight,
    );
    expect(fits).toBe(true);
    const bottom = await page
      .locator('.wall-legend')
      .evaluate((e) => e.getBoundingClientRect().bottom);
    expect(bottom).toBeLessThanOrEqual(await page.evaluate(() => innerHeight));
  });

  test('more Red and action tiles than the screen holds: the wall says some are not shown, never passing as complete', async ({
    page,
  }) => {
    const reds = Array.from({ length: 90 }, () => wall({ zone: 'red', arrivedAt: ago(3) }));
    await openWall(page, wallApi(reds));
    await expect(page.getByTestId('overfull')).toContainText('some who need action are not shown');
  });

  test('a full department that fits shows no "too many" warning', async ({ page }) => {
    await openWall(page, wallApi(department()));
    await expect(group(page, 'Red').getByTestId('tile').first()).toBeVisible();
    await expect(page.getByTestId('overfull')).toHaveCount(0);
  });
});
