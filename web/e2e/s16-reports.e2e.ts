import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { FUNDER, FUNDER_CONTENT, LIST, MONTH, SITE_CONTENT, report } from './reports-data';
import { smallText } from './text-size';

/** S16 reports (ADR 0040): the inbox, one report on a page, the print view, and the mark that a person sent it. */
async function open(page: Page, role = 'HospitalManager') {
  const api = new FakeApi({ ...sessionFor(role, 'Leela P'), deviceKind: 'laptop' });
  api.signedIn = api.account;
  let events: ReturnType<typeof report>['events'] = [];
  const at = '2026-12-10T04:00:00Z';
  api.answers.set('GET /reports', () => ({
    status: 200,
    body: role === 'HospitalManager' ? LIST : { more: true, reports: [FUNDER, ...LIST.reports] },
  }));
  api.answers.set(`GET /reports/${MONTH.id}`, () => ({
    status: 200,
    body: report(MONTH, SITE_CONTENT, { events }),
  }));
  api.answers.set(`GET /reports/${FUNDER.id}`, () => ({
    status: 200,
    body: report(FUNDER, FUNDER_CONTENT),
  }));
  api.answers.set(`GET /reports/${LIST.reports[0].id}`, () => ({
    status: 409,
    body: {
      code: 'report_changed',
      title: 'The stored report does not match its hash, so it is not shown. Tell the system admin',
    },
  }));
  for (const r of [MONTH, FUNDER])
    api.answers.set(`POST /reports/${r.id}/opened`, () => ({ status: 204 }));
  api.answers.set(`POST /reports/${MONTH.id}/forwarded`, () => {
    events = [{ kind: 'forwarded', recipient: 'dhs', person: 'Leela P', at }];
    return { status: 204 };
  });
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  await page.getByRole('link', { name: 'Reports' }).click();
  return api;
}
const inbox = (page: Page) => page.getByRole('region', { name: 'Reports' });

test.describe('S16 reports', () => {
  test('a manager opens the monthly report, sends it and records to whom', async ({ page }) => {
    const api = await open(page);
    const month = inbox(page).getByRole('button', { name: /November 2026/ });
    await expect(month).toContainText('New');
    await expect(month).toContainText('Revision 2');
    await month.click();
    await expect(
      page.getByRole('heading', { name: 'Monthly consolidated triage report' }),
    ).toBeVisible();
    await expect(page.getByText('Only 70 of 3,120 arrivals have a full record')).toBeVisible();
    await expect(page.getByText(/^SHA-256 9f86/)).toBeVisible();
    await expect(month).toContainText('Opened');
    expect(api.sent('POST', `/reports/${MONTH.id}/opened`)).toHaveLength(1);

    const to = page.getByLabel('Sent it yourself? Note who got it');
    await expect(to.locator('option')).toHaveText([
      'Director of Health Services',
      'Director of Medical Education',
      'Head of the hospital',
    ]);
    await page.getByRole('button', { name: 'Mark as sent', exact: true }).click();
    await expect(
      page.getByText('Marked as sent to the Director of Health Services', { exact: true }),
    ).toBeVisible();
    await expect(
      page.getByText('Marked as sent to the Director of Health Services by Leela P'),
    ).toBeVisible();
    await expect(month).toContainText('Sent');
  });

  test('a report that does not match its hash is not shown', async ({ page }) => {
    await open(page);
    await inbox(page)
      .getByRole('button', { name: /9 Dec 2026/ })
      .click();
    await expect(page.getByRole('alert')).toContainText('does not match its hash');
    await expect(page.getByRole('article')).toHaveCount(0);
  });

  test('the coordinator reads the progress report: switches against the plan, no comparison', async ({
    page,
  }) => {
    await open(page, 'Coordinator');
    await inbox(page)
      .getByRole('button', { name: /Progress for the funder/ })
      .click();
    await expect(page.getByRole('row', { name: /S01.*Switched, as planned/ })).toBeVisible();
    await expect(page.getByRole('row', { name: /S02.*Switched, 7 d late/ })).toBeVisible();
    await expect(
      page.getByRole('row', { name: /S03.*Planned day passed, no switch recorded/ }),
    ).toBeVisible();
    await expect(page.getByText('does not compare the time before and after')).toBeVisible();
  });

  test('the print view is the report alone, black on white also in the dark theme', async ({
    page,
  }) => {
    await open(page);
    await inbox(page)
      .getByRole('button', { name: /November 2026/ })
      .click();
    await expect(page.getByRole('article')).toBeVisible();
    await page.evaluate(() => document.documentElement.classList.add('dark'));
    await page.emulateMedia({ media: 'print' });
    await expect(inbox(page)).toBeHidden();
    await expect(page.getByRole('navigation', { name: 'Screens' })).toBeHidden();
    await expect(page.getByRole('button', { name: 'Print or save as PDF' })).toBeHidden();
    await expect(page.getByRole('article')).toBeVisible();
    await expect(page.getByRole('article')).toHaveCSS('color', 'rgb(0, 0, 0)');
    // Without this the browser leaves the bars and the zone colours off the paper.
    await expect(page.getByRole('article').locator('.month i').first()).toHaveCSS(
      'print-color-adjust',
      'exact',
    );
    await expect(page.getByRole('article').locator('th-zone-chip span').first()).toHaveCSS(
      'print-color-adjust',
      'exact',
    );
    // The whole report is on paper, not only the part that was on screen.
    const cut = await page.getByRole('article').evaluate((el) => {
      const reader = el.parentElement!;
      return reader.scrollHeight - reader.clientHeight;
    });
    expect(cut).toBeLessThanOrEqual(0);
    if (process.env['SHOTS'])
      await page.screenshot({ path: `${process.env['SHOTS']}/report-print.png`, fullPage: true });
  });

  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility findings, small text or sideways scroll, ${colorScheme}`, async ({
      page,
    }) => {
      await open(page, 'Coordinator');
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      for (const [name, button] of [
        ['month', /November 2026.*Monthly/],
        ['funder', /Progress for the funder/],
      ] as const) {
        await inbox(page).getByRole('button', { name: button }).click();
        await expect(
          page.getByRole('heading', {
            level: 2,
            name: name === 'month' ? 'Monthly consolidated triage report' : 'Study progress report',
          }),
        ).toBeVisible();
        if (process.env['SHOTS'])
          await page.screenshot({
            path: `${process.env['SHOTS']}/report-${name}-${page.viewportSize()!.width}-${colorScheme}.png`,
          });
        // The top bar's person button, excused in a11y.e2e.ts: its name says more than the initials on it.
        const axe = new AxeBuilder({ page }).exclude('[data-testid="person"]');
        expect((await axe.analyze()).violations).toEqual([]);
        expect(await smallText(page.locator('th-reports-screen'))).toEqual([]);
        const wide = await page
          .locator('.reader')
          .evaluate((el) => el.scrollWidth - el.clientWidth);
        expect(wide).toBeLessThanOrEqual(0);
      }
    });
});
