import { type Page, expect, test } from '@playwright/test';
import { department, openWall, wall, wallApi } from './wall-board-data';
import { ago, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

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
      /No signs of life · doctor now\s*061/,
      /Rules say Red\s*058/,
      /Red\s*not seen\s*052/,
    ]);
    await expect(group(page, 'Not triaged').getByTestId('tile')).toHaveCount(2);
    await expect(group(page, 'Red').getByTestId('tile')).toHaveCount(2);
    // Rules more urgent sort first in their group (ADR 0019 §5); seen last.
    await expect(group(page, 'Green').getByTestId('tile').first()).toContainText('058');
    await expect(group(page, 'Green').getByTestId('tile').last()).toContainText('040');
    await expect(group(page, 'Yellow')).toContainText('1 over target');
    await expect(tile(page, '052')).toContainText('4 min over');
    await expect(tile(page, '058')).toContainText('Rules: Red');
    await expect(tile(page, '047')).toContainText('Re-triage 4 min late');
    await expect(tile(page, '041')).toContainText('18 min over');
    await expect(tile(page, '049')).toContainText('Re-triage in 3 min');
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
    // One hub connection: the screen opens it, the app shell does not open a second one for a TV.
    expect(paths.filter((p) => p === 'POST /hubs/live/negotiate')).toHaveLength(1);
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
    // The census greys with the board: a bright "23 in department" beside "Not live" would read as current.
    await expect(page.getByTestId('census')).toHaveCSS('opacity', '0.5');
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

  test('a signed-in staff browser that opens /wall is sent to its own screen, never paired and never shows a code', async ({
    page,
  }) => {
    const api = wallApi(null);
    api.signedIn = api.account;
    api.answers.set('GET /wall-board', () => ({ status: 403, body: { code: 'wall_board_only' } }));
    await openWall(page, api);

    await expect(page).not.toHaveURL(/\/wall/);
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

  test('action tiles alone overflow: the wall still fits, the legend shows, and "+N more" says how many need action (D1)', async ({
    page,
  }) => {
    const late = (i: number) =>
      wall({
        zone: 'green',
        arrivedAt: ago(200 + i),
        timerState: 'overdue',
        nextRetriageDueAt: ago(30 + i),
      });
    await openWall(
      page,
      wallApi([...department(), ...Array.from({ length: 60 }, (_, i) => late(i))]),
    );

    const more = group(page, 'Green').getByTestId('more');
    await expect(more).toContainText(/more · \d+ need action/);
    await expect(page.getByTestId('overfull')).toContainText(/\d+ need action behind "\+ more"/);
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

  test('a full department that fits shows no "too many" warning', async ({ page }) => {
    await openWall(page, wallApi(department()));
    await expect(group(page, 'Red').getByTestId('tile').first()).toBeVisible();
    await expect(page.getByTestId('overfull')).toHaveCount(0);
  });

  test('read at 3 m: tokens, waits, statuses, group counts and "Needs doctor now" are at least 28 px on a 1080p TV', async ({
    page,
  }) => {
    test.skip(test.info().project.name !== 'tv-1920', '1920×1080 only');
    await openWall(page, wallApi());
    await expect(page.getByTestId('live')).toHaveText('Live');
    const sizes = await page.evaluate(() =>
      [
        '.wall-item .tok',
        '.wall-item .wait-n',
        '[data-testid="tile-status"] .pill',
        '.wall-item > .st.with',
        '[data-testid="group-count"]',
        '.wall-grp-h .target',
        '.wall-grp-h .late',
        '.wall-needs .tok',
        '.wall-needs .item',
        '.wall-h',
      ].map((sel) => {
        const all = [...document.querySelectorAll<HTMLElement>(sel)];
        return [
          sel,
          all.length,
          Math.min(...all.map((e) => parseFloat(getComputedStyle(e).fontSize))),
        ] as const;
      }),
    );
    for (const [sel, count, px] of sizes) {
      expect(count, sel).toBeGreaterThan(0);
      expect(px, sel).toBeGreaterThanOrEqual(28);
    }
  });

  test('a live update with hidden tiles never redraws the whole department first (no flicker), and keeps the order', async ({
    page,
  }) => {
    const many = [
      ...department(),
      ...Array.from({ length: 40 }, () => wall({ zone: 'green', arrivedAt: ago(15) })),
    ];
    const api = wallApi(many);
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');
    await expect(group(page, 'Green').getByTestId('more')).toBeVisible();
    const before = await page.getByTestId('tile').count();
    await page.evaluate(() => {
      const w = window as unknown as { maxTiles: number };
      w.maxTiles = 0;
      new MutationObserver(() => {
        w.maxTiles = Math.max(w.maxTiles, document.querySelectorAll('[data-testid="tile"]').length);
      }).observe(document.body, { childList: true, subtree: true });
    });

    api.wallBoard = [...many, wall({ token: '099', zone: 'green', arrivedAt: ago(1) })];
    hub.push('wallChanged', { version: 41 });
    await expect(group(page, 'Green').getByTestId('more')).toContainText(/\+\d+/);
    await page.waitForTimeout(1_000);

    // No in-between frame shows more tiles than the board settles on: a full redraw would draw all 54 first. The settled
    // count may exceed `before` by a row or more when room freed earlier (a late web font shrinks a panel) is filled on this
    // update; that is a fill, not a flicker.
    const most = await page.evaluate(() => (window as unknown as { maxTiles: number }).maxTiles);
    const settled = await page.getByTestId('tile').count();
    expect(settled).toBeGreaterThanOrEqual(before);
    expect(settled).toBeLessThan(many.length);
    expect(most).toBeLessThanOrEqual(settled);
  });

  test('reduced motion: a new tile appears with no slide or ring, and the burn-in shift does not glide', async ({
    page,
  }) => {
    await page.emulateMedia({ reducedMotion: 'reduce' });
    const api = wallApi();
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');

    api.wallBoard = [...department(), wall({ token: '066', zone: 'green', arrivedAt: ago(1) })];
    hub.push('wallChanged', { version: 41 });
    await expect(tile(page, '066')).toBeVisible();

    const moving = await tile(page, '066').evaluate(
      (e) => e.getAnimations({ subtree: true }).length,
    );
    expect(moving).toBe(0);
    const glide = await page
      .locator('.wall')
      .evaluate((e) => getComputedStyle(e).transitionDuration);
    expect(glide).toMatch(/^0s/);
  });

  test('a new tile slides in and holds a petrol ring; the first board drawn does not animate', async ({
    page,
  }) => {
    // The enter class lives only while it animates: record every tile that gets it, from the first board on.
    await page.addInitScript(() => {
      const w = window as unknown as { arrived: string[] };
      w.arrived = [];
      new MutationObserver((list) => {
        for (const m of list) {
          const el = m.target;
          if (el instanceof HTMLElement && el.classList.contains('wall-arrive'))
            w.arrived.push(el.textContent?.trim().slice(0, 3) ?? '');
        }
      }).observe(document, { subtree: true, attributes: true, attributeFilter: ['class'] });
    });

    const base = department();
    const api = wallApi(base);
    const hub = await openWall(page, api);
    await expect(page.getByTestId('live')).toHaveText('Live');
    await page.waitForTimeout(600);
    api.wallBoard = [...base, wall({ token: '066', zone: 'green', arrivedAt: ago(1) })];
    hub.push('wallChanged', { version: 41 });
    await expect(tile(page, '066')).toBeVisible();
    expect(await page.evaluate(() => (window as unknown as { arrived: string[] }).arrived)).toEqual(
      ['066'],
    );
    // The ring holds for about 2 s, not just the 200 ms slide.
    await page.waitForTimeout(1_200);
    await expect(tile(page, '066')).toHaveClass(/wall-arrive/);
  });

  for (const [w, h] of [
    [1920, 1080],
    [3840, 2160],
  ] as const) {
    test(`when room frees up, hidden tiles come back without a reload (${w}×${h})`, async ({
      page,
    }) => {
      test.skip(test.info().project.name !== 'tv-1920', 'sets its own TV size');
      await page.setViewportSize({ width: w, height: h });
      const base = department();
      const quiet = Array.from({ length: 40 }, () => wall({ zone: 'green', arrivedAt: ago(15) }));
      const api = wallApi([...base, ...quiet]);
      const hub = await openWall(page, api);
      await expect(page.getByTestId('live')).toHaveText('Live');
      await expect(group(page, 'Green').getByTestId('more')).toBeVisible();

      // Most quiet patients leave: everyone left fits, so nobody stays behind "+N more".
      api.wallBoard = [...base, ...quiet.slice(0, 8)];
      hub.push('wallChanged', { version: 41 });

      await expect(group(page, 'Green').getByTestId('more')).toHaveCount(0);
      await expect(group(page, 'Green').getByTestId('tile')).toHaveCount(6 + 8);
      const fits = await page.evaluate(() => document.documentElement.scrollHeight <= innerHeight);
      expect(fits).toBe(true);
    });
  }
});
