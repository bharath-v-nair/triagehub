import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor } from './fake-api';
import { smallText } from './text-size';
import { setDark } from './theme';

/** The public page (ADR 0050): totals for anyone, no sign-in. Made-up figures. */
const WEEKS = Array.from({ length: 12 }, (_, i) =>
  new Date(Date.UTC(2026, 8, 21 + 7 * i)).toISOString().slice(0, 10),
);
const site = (n: number, base: number) => {
  const weeks = WEEKS.map((_, i) =>
    base === 0 || (n === 6 && i < 3) ? null : base + ((i * 7 + n * 3) % 5) * 10,
  );
  const known = weeks.filter((w) => w !== null);
  return {
    code: `S0${n}`,
    name: n === 1 ? 'Government Medical College, Thiruvananthapuram' : `Site ${n}`,
    arrivals: known.length ? known.reduce((a, b) => a + b, 0) : null,
    weeks,
  };
};
const SITES = [820, 640, 510, 450, 390, 120, 0].map((base, i) => site(i + 1, base));
const FIGURES = {
  isDemo: true,
  computedAt: '2026-12-21T03:30:00Z',
  from: WEEKS[0],
  to: '2026-12-13',
  hiddenBelow: 10,
  roundedTo: 10,
  arrivals: SITES.reduce((n, s) => n + (s.arrivals ?? 0), 0),
  weeks: WEEKS.map((startsOn, i) => ({
    startsOn,
    arrivals: SITES.reduce((n, s) => n + (s.weeks[i] ?? 0), 0),
    hospitals: SITES.filter((s) => s.weeks[i] !== null).length,
  })),
  sites: SITES,
};

async function open(
  page: Page,
  answer: () => { status: number; body?: unknown } = () => ({ status: 200, body: FIGURES }),
) {
  const api = new FakeApi(sessionFor('Nurse'));
  api.answers.set('GET /public/figures', answer);
  await api.attach(page);
  await page.goto('/public');
}

test.describe('Public figures', () => {
  test('anyone reads the totals, marked as demo data, without a sign-in', async ({ page }) => {
    await open(page);
    await expect(page).toHaveURL(/\/public$/);
    await expect(page.getByRole('heading', { level: 1 })).toHaveText(
      /^About [\d,]+ emergency visits in 12 weeks$/,
    );
    await expect(page.getByText('Demo data: generated, no real patients')).toBeVisible();
    await expect(page.getByText("Figures from 6 of the study's 7 hospitals")).toBeVisible();
    await expect(page.getByText('Waiting times are not here')).toBeVisible();
  });

  test('a picked week shows its count for every hospital', async ({ page }) => {
    await open(page);
    await expect(page.getByRole('button', { name: /^7 Dec to 13 Dec: / })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    await page.getByRole('button', { name: /^21 Sep to 27 Sep: / }).click();
    await expect(page.getByText(/21 to 27 Sep: .* from 5 of 7 hospitals/)).toBeVisible();
    await expect(page.getByRole('columnheader', { name: '21 to 27 Sep' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Previous week' })).toBeDisabled();
    await page.getByRole('button', { name: 'Next week' }).click();
    await expect(page.getByRole('columnheader', { name: '28 Sep to 4 Oct' })).toBeVisible();
    const row = page.getByRole('row', { name: /^Site 6/ });
    await expect(row).toContainText('–');
    await expect(row).not.toContainText(/(^|\s)0(\s|$)/);
  });

  test('a server that does not publish says so, and a failed load can be tried again', async ({
    page,
  }) => {
    let status = 404;
    await open(page, () => ({ status, body: status === 200 ? FIGURES : {} }));
    await expect(page.getByRole('heading', { name: 'No public figures here' })).toBeVisible();
    status = 503;
    await page.reload();
    await expect(page.getByRole('alert')).toContainText('could not be loaded');
    status = 200;
    await page.getByRole('button', { name: 'Try again' }).click();
    await expect(page.getByRole('heading', { level: 1 })).toContainText('emergency visits');
  });

  test('no data yet: no figure anywhere, never a 0', async ({ page }) => {
    await open(page, () => ({
      status: 200,
      body: {
        ...FIGURES,
        arrivals: null,
        weeks: FIGURES.weeks.map((w) => ({ ...w, arrivals: null, hospitals: 0 })),
        sites: SITES.map((s) => ({ ...s, arrivals: null, weeks: s.weeks.map(() => null) })),
      },
    }));
    await expect(page.getByRole('heading', { name: 'No figures to show yet' })).toBeVisible();
    await expect(page.locator('.bar')).toHaveCount(0);
  });

  for (const [name, width] of [
    ['phone', 360],
    ['laptop', 1366],
  ] as const) {
    test(`fits a ${name}, is readable and passes the accessibility check in light and dark`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height: 800 });
      await open(page);
      await expect(page.getByRole('table')).toBeVisible();
      expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
        width,
      );
      expect(await smallText(page.locator('.page'))).toEqual([]);
      for (const dark of [false, true]) {
        await setDark(page, dark);
        expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
        if (process.env['SHOTS'])
          await page.screenshot({
            path: `${process.env['SHOTS']}/s24-${name}${dark ? '-dark' : ''}.png`,
            fullPage: true,
          });
      }
    });
  }
});
