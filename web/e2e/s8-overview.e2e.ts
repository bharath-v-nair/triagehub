import { type Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { smallText } from './text-size';

// S8 seven-site overview (step 1.11). The fixture is the real GET /overview/sites answer for the synthetic demo at
// 14:00 IST on 10 Nov 2026 (seed 11): S01–S04 on TriageHub, S05–S07 control, period 5 of 8. The demo lowers some zones
// (ADR 0023). OverviewFixtureTests checks the file is that answer; WRITE_S8_FIXTURE=1 on that test rewrites it.
const OVERVIEW = JSON.parse(readFileSync(resolve(__dirname, 's8-overview.json'), 'utf8'));
// Zone fills (ADR 0019 §4: zone colours mean zones only) and the violet urgency family.
const FORBIDDEN = [
  'rgb(164, 22, 26)',
  'rgb(245, 184, 0)',
  'rgb(0, 122, 99)',
  'rgb(91, 33, 182)',
  'rgb(59, 15, 122)',
];

export async function open(
  page: Page,
  answer: (n: number) => { status: number; body?: unknown } = () => ({
    status: 200,
    body: OVERVIEW,
  }),
) {
  const api = new FakeApi({ ...sessionFor('Coordinator', 'Leela M'), deviceKind: 'laptop' });
  api.signedIn = api.account;
  let calls = 0;
  api.answers.set('GET /overview/sites', () => answer(++calls));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  return api;
}

test.describe('S8 seven-site overview', () => {
  test('on a phone each site is a card with the same figures, and nothing scrolls sideways inside S8', async ({
    page,
  }) => {
    test.skip((page.viewportSize()?.width ?? 0) >= 768, 'phone layout only');
    await open(page);
    const cards = page.locator('.site-cards li');
    await expect(cards).toHaveCount(7);
    await expect(cards.first()).toContainText('S01');
    await expect(cards.first()).toContainText('10 min');
    await expect(page.locator('table.sites')).toBeHidden();
    const overflow = await page
      .locator('th-overview-screen')
      .evaluate((el) => el.scrollWidth - el.clientWidth);
    expect(overflow).toBeLessThanOrEqual(0);
  });

  test('a coordinator lands on it and sees where the trial is', async ({ page }) => {
    await open(page);
    await expect(page).toHaveURL(/\/overview$/);
    await expect(page).toHaveTitle(/Seven-site overview/);
    // The shell drops the screen name from its header on a phone; on a laptop it names the screen.
    if ((page.viewportSize()?.width ?? 0) >= 768)
      await expect(
        page.getByRole('banner').getByRole('heading', { level: 1, name: 'Seven-site overview' }),
      ).toBeVisible();
    await expect(page.getByRole('heading', { level: 2 })).toHaveText(
      /Period 5 of 8\s*29 Oct – 27 Nov/,
    );
    await expect(page.getByText('4 of 7 sites')).toBeVisible();
    await expect(page.locator('.facts')).toContainText('S05 on 28 Nov');
    await expect(page.getByText('Updated 14:00 · every minute')).toBeVisible();
  });

  test('the sites table gives each site its mode, today and the last 7 days', async ({ page }) => {
    test.skip(
      (page.viewportSize()?.width ?? 0) < 768,
      'a phone shows site cards instead of the table',
    );
    await open(page);
    const rows = page.locator('table.sites tbody tr');
    await expect(rows).toHaveCount(7);
    const s01 = rows.filter({ hasText: 'S01' });
    await expect(s01).toContainText('TriageHub');
    await expect(s01).toContainText('Since 31 Jul');
    await expect(s01).toContainText('Lead site');
    await expect(rows.filter({ hasText: 'S02' })).not.toContainText('Trial site');
    await expect(s01).toContainText('118');
    await expect(s01).toContainText('10 min');
    await expect(s01).toContainText('4 not yet triaged');
    await expect(s01).toContainText('96%'); // 1848 of 1917 complete
    await expect(s01).toContainText('89%'); // 576 of 649 re-triages on time
    const s05 = rows.filter({ hasText: 'S05' });
    await expect(s05).toContainText('Control');
    await expect(s05).toContainText('Switches 28 Nov');
    await expect(s05).toContainText('24 min');
  });

  test('the wedge is a staircase: TriageHub from period n at site n, planned periods without numbers', async ({
    page,
  }) => {
    await open(page);
    const wedge = page.locator('table.wedge');
    await expect(wedge.locator('tbody tr')).toHaveCount(7);
    await expect(wedge.locator('td.c')).toHaveCount(56);
    await expect(wedge.locator('thead th.now')).toContainText(/Period 5\s*Now\s*29 Oct · so far/);
    await expect(wedge.locator('td.c.now')).toHaveCount(7);
    for (let n = 1; n <= 7; n++) {
      const cells = wedge
        .locator('tbody tr')
        .nth(n - 1)
        .locator('td.c');
      for (let k = 0; k < 8; k++) {
        await expect(cells.nth(k)).toHaveClass(
          new RegExp(k >= n ? '\\btriagehub\\b' : '\\bcontrol\\b'),
        );
      }
    }
    await expect(wedge.locator('td.c.planned .m')).toHaveCount(0);
    await expect(
      wedge.getByText('S01, period 1: Control, done, median door to triage 20 min, 8,411 arrivals'),
    ).toBeAttached();
    await expect(
      page.getByText(/invented for this demonstration; it is not a trial result/),
    ).toBeVisible();
  });

  test("the trial's question at a glance: door to triage by arm, labelled crude", async ({
    page,
  }) => {
    await open(page);
    const crude = page.getByRole('region', {
      name: 'Door to triage by site mode, crude comparison',
    });
    // The fixture's done and current periods: control medians 19–25 min, TriageHub 8–12 min.
    await expect(crude.locator('.mode-fig.control')).toContainText(/Control periods\s*2\d\s*min/);
    await expect(crude.locator('.mode-fig.triagehub')).toContainText(
      /TriageHub periods\s*(?:[89]|1[0-2])\s*min/,
    );
    await expect(crude).toContainText('Crude, not a trial result');
    await expect(crude).toContainText(/of \d+ site-periods/);
    // DESIGN.md: no text under 14 px, on a laptop and on a phone.
    expect(await smallText(page.locator('th-overview-screen'))).toEqual([]);
  });

  test('lowered zones: this period and since the switch per site, reasons most used first (ADR 0023)', async ({
    page,
  }) => {
    await open(page);
    const card = page.getByTestId('lowering');
    const row = (code: string) => card.getByRole('row').filter({ hasText: code });
    const s01 = OVERVIEW.sites[0].periods.filter(
      (p: { mode: string; state: string }) => p.mode === 'triagehub' && p.state !== 'planned',
    );
    const now = s01.find((p: { index: number }) => p.index === OVERVIEW.currentPeriod).lowering;
    const pct = (l: number, t: number) => `${Math.round((l / t) * 100)}%`;
    const sum = (k: 'lowered' | 'triages') =>
      s01.reduce((n: number, p: { lowering: Record<string, number> }) => n + p.lowering[k], 0);
    const cells = row('S01').getByRole('cell');
    await expect(cells.nth(0)).toHaveText(
      `${pct(now.lowered, now.triages)}${now.lowered} of ${now.triages.toLocaleString('en-IN')}`,
    );
    await expect(cells.nth(1)).toContainText(pct(sum('lowered'), sum('triages')));
    // The reasons are a list, the most used first.
    await expect(cells.nth(2).getByRole('listitem').first()).toHaveText(
      /^\s*Re-measured: now normal \d/,
    );
    await expect(row('S05')).toContainText('Not on TriageHub yet');
    await expect(
      page.locator('.lower-note').filter({ hasText: 'Only a doctor can lower Red.' }),
    ).toBeVisible();
  });

  test('no zone colour and no urgency violet anywhere on the screen', async ({ page }) => {
    await open(page);
    await expect(page.locator('table.wedge td.c')).toHaveCount(56);
    const colours = await page
      .locator('main, th-overview-screen')
      .first()
      .evaluate((root) =>
        [...root.querySelectorAll('*')].flatMap((el) => {
          const s = getComputedStyle(el);
          return [s.backgroundColor, s.color, s.borderTopColor];
        }),
      );
    expect(colours.filter((c) => FORBIDDEN.includes(c))).toEqual([]);
  });

  test('a failed refresh keeps the last figures and says so', async ({ page }) => {
    await page.clock.install();
    await open(page, (n) => (n === 1 ? { status: 200, body: OVERVIEW } : { status: 0 }));
    await expect(page.locator('table.wedge tbody tr')).toHaveCount(7);
    await page.clock.runFor(61_000);
    await expect(page.getByText('Could not refresh · showing 14:00')).toBeVisible();
    await expect(page.locator('table.wedge tbody tr')).toHaveCount(7);
  });

  test('a site role is refused by the server and sees why', async ({ page }) => {
    await open(page, () => ({
      status: 403,
      body: { status: 403, code: 'forbidden', title: 'forbidden' },
    }));
    await expect(
      page.getByText('The seven-site overview is for the central trial team.'),
    ).toBeVisible();
  });
});
