import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { HOSPITAL } from './hospital-data';
import { smallText } from './text-size';

/** S9 hospital dashboard (ADR 0039): the manager's own hospital, now and today. */
async function open(
  page: Page,
  answer: () => { status: number; body?: unknown } = () => ({ status: 200, body: HOSPITAL }),
) {
  const api = new FakeApi({ ...sessionFor('HospitalManager', 'Leela P'), deviceKind: 'laptop' });
  api.signedIn = api.account;
  api.answers.set('GET /hospital/today', answer);
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
}

test.describe('S9 hospital dashboard', () => {
  test('the manager lands on it and reads the most urgent thing first', async ({ page }) => {
    await open(page);
    await expect(page).toHaveURL(/\/hospital$/);
    await expect(
      page.getByRole('heading', { name: '1 Red patient has waited over 10 min for a doctor' }),
    ).toBeVisible();
    await expect(
      page.getByText('Longest wait 16 min · 5 others past their target · 2 re-triages overdue'),
    ).toBeVisible();
    await expect(page.getByText('19 more than usual by this time').first()).toBeVisible();
    await expect(page.getByText('Discharged')).toBeVisible();
    await expect(page.getByRole('row', { name: /Red.*to a doctor.*66%.*6 of 9/ })).toBeVisible();
  });

  test('a day with no history and no arrivals says so and draws no typical line', async ({
    page,
  }) => {
    const wait = { within: 0, over: 0, waiting: 0, medianMinutes: null };
    await open(page, () => ({
      status: 200,
      body: {
        ...HOSPITAL,
        figures: {
          ...HOSPITAL.figures,
          arrivals: 0,
          lwbs: 0,
          triage: wait,
          dispositions: {},
          zones: HOSPITAL.figures.zones.map((z) => ({ ...z, arrivals: 0, doctor: wait })),
        },
        arrivals: {
          soFar: 0,
          typicalSoFar: null,
          typicalPerDay: null,
          typicalDays: null,
          hours: HOSPITAL.arrivals.hours.map((h) => ({
            ...h,
            count: h.count === null ? null : 0,
            typical: null,
          })),
        },
      },
    }));
    await expect(page.getByText('No typical day yet: too little history')).toBeVisible();
    await expect(page.getByText("No doctor's decision yet today.")).toBeVisible();
    await expect(page.locator('path.typical')).toHaveCount(0);
  });

  test('a failed load says what to do and can be tried again', async ({ page }) => {
    let up = false;
    await open(page, () => (up ? { status: 200, body: HOSPITAL } : { status: 500, body: {} }));
    await expect(page.getByText('The figures did not load')).toBeVisible();
    up = true;
    await page.getByRole('button', { name: 'Try now' }).click();
    await expect(page.getByRole('heading', { name: 'In the ED now' })).toBeVisible();
  });

  test('a refresh that fails keeps the figures and says how old they are; a 403 removes them', async ({
    page,
  }) => {
    await page.clock.install();
    let status = 200;
    await open(page, () => ({ status, body: status === 200 ? HOSPITAL : {} }));
    await expect(page.getByText('every minute')).toBeVisible();
    status = 500;
    await page.clock.runFor(61_000);
    await expect(page.getByText(/Could not refresh · showing \d\d:\d\d/)).toBeVisible();
    await expect(page.getByText('every minute')).toHaveCount(0);
    await expect(page.getByRole('heading', { name: 'In the ED now' })).toBeVisible();
    status = 403;
    await page.clock.runFor(61_000);
    await expect(page.getByText("This screen is for the hospital's manager")).toBeVisible();
    await expect(page.getByRole('heading', { name: 'In the ED now' })).toHaveCount(0);
  });

  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility findings, small text or sideways scroll, ${colorScheme}`, async ({
      page,
    }) => {
      await page.clock.setFixedTime(HOSPITAL.asOf);
      await open(page);
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      await expect(page.getByRole('heading', { name: 'In the ED now' })).toBeVisible();
      if (process.env['SHOTS'])
        await page.screenshot({
          path: `${process.env['SHOTS']}/hospital-${page.viewportSize()!.width}-${colorScheme}.png`,
        });
      if (process.env['SHOTS'])
        await page.locator('.two').screenshot({
          path: `${process.env['SHOTS']}/hospital-${page.viewportSize()!.width}-${colorScheme}-below.png`,
        });
      // The top bar's person button, excused in a11y.e2e.ts: its name says more than the initials on it.
      const axe = new AxeBuilder({ page }).exclude('[data-testid="person"]');
      expect((await axe.analyze()).violations).toEqual([]);
      expect(await smallText(page.locator('th-hospital-screen'))).toEqual([]);
      const wide = await page
        .locator('th-hospital-screen')
        .evaluate((el) => el.scrollWidth - el.clientWidth);
      expect(wide).toBeLessThanOrEqual(0);
    });
});
