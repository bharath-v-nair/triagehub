import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import type { components } from '../src/app/core/api/schema';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { smallText } from './text-size';

type Found = components['schemas']['AuditSearch'];
type Row = Found['rows'][number];
const ID = '00000000-0000-7000-8000-000000000101';
const row = (time: string, action: string, entity: string, over: Partial<Row> = {}): Row => ({
  at: `2026-12-08T${time}+05:30`,
  site: 'S01',
  role: 'Nurse',
  person: 'Asha R',
  action,
  entity,
  fields: [],
  intact: true,
  visit: null,
  ...over,
});
const visit = { arrivalId: ID, token: '101', day: '2026-12-08' };
const ROWS: Row[] = [
  row('14:05:10', 'record.view', 'registration.arrival', {
    role: 'Doctor',
    person: 'Dr Anil K',
    visit,
  }),
  row('13:58:41', 'session.pin_failed', 'identity.device_session'),
  row('10:20:03', 'update', 'triage.arrival_state', {
    fields: ['zone', 'next_retriage_due_at'],
    visit,
  }),
  row('10:20:03', 'insert', 'triage.triage', { visit, intact: false }),
  row('09:02:55', 'patient.search', 'registration.patient', { role: 'DEO', person: 'Binu T' }),
  row('08:55:00', 'session.sign_in_failed', 'identity.device', { role: null, person: null }),
];

/** S10 audit search (ADR 0046), with made-up rows. */
async function open(page: Page, role: 'Admin' | 'ClinicalArchitect', central = true) {
  const api = new FakeApi({ ...sessionFor(role, 'Sree M'), deviceKind: 'laptop', central });
  api.signedIn = api.account;
  const asked: URLSearchParams[] = [];
  api.answers.set('GET /audit/search', (request) => {
    asked.push(new URL(request.url()).searchParams);
    return {
      status: 200,
      body: {
        more: false,
        rows: ROWS.map((r) => (role === 'Admin' ? r : { ...r, person: null })),
      },
    };
  });
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  await page.getByRole('link', { name: 'Timeline' }).click();
  await page.getByRole('link', { name: 'Audit log' }).click();
  return { api, asked };
}
async function search(page: Page) {
  await page.getByLabel('First day').fill('2026-12-07');
  await page.getByLabel('Last day').fill('2026-12-08');
  await page.getByRole('button', { name: 'Search' }).click();
}

test.describe('S10 audit search', () => {
  test('an admin searches by person, and the name stays out of the address', async ({ page }) => {
    const { asked } = await open(page, 'Admin');
    // Nothing is asked, and so nothing is logged, before the first search.
    expect(asked).toHaveLength(0);
    await page.getByLabel('Person').fill('asha');
    await page.getByLabel('What was done').selectOption('changed');
    await search(page);
    const table = page.getByRole('region', { name: 'Rows of the audit log' });
    await expect(table.getByRole('row')).toHaveCount(ROWS.length + 1);
    await expect(page.getByText('6 rows, newest first')).toBeVisible();
    await expect(table.getByText('Wrong PIN')).toBeVisible();
    await expect(table.getByText('No one signed in')).toBeVisible();
    await expect(table.getByText('zone, time of the next re-triage')).toBeVisible();
    await expect(page.getByText('1 row may have been altered after writing')).toBeVisible();
    expect(Object.fromEntries(asked[0])).toEqual({
      from: '2026-12-07',
      to: '2026-12-08',
      kind: 'changed',
      person: 'asha',
    });
    expect(page.url()).toContain('kind=changed');
    expect(page.url()).not.toContain('asha');
    // The same search again asks again.
    await page.getByRole('button', { name: 'Search' }).click();
    await expect.poll(() => asked.length).toBe(2);
  });

  test('a row leads to its visit, and the way back keeps the filters', async ({ page }) => {
    const { api, asked } = await open(page, 'Admin');
    api.answers.set(`GET /timeline/${ID}`, () => ({
      status: 404,
      body: { code: 'not_found', title: 'No visit with this id' },
    }));
    await page.getByLabel('Role').selectOption('Nurse');
    await search(page);
    await page.getByRole('link', { name: 'Token 101, 2026-12-08' }).first().click();
    await expect(page).toHaveURL(new RegExp(`/timeline\\?arrival=${ID}$`));
    await page.goBack();
    await expect(page.getByLabel('Role')).toHaveValue('Nurse');
    await expect(page.getByLabel('First day')).toHaveValue('2026-12-07');
    await expect.poll(() => asked.length).toBe(2);
  });

  test('too many days are refused before anything is asked', async ({ page }) => {
    const { asked } = await open(page, 'Admin');
    await page.getByLabel('First day').fill('2026-10-01');
    await page.getByLabel('Last day').fill('2026-12-08');
    await page.getByRole('button', { name: 'Search' }).click();
    await expect(page.getByRole('alert')).toContainText('Search at most 31 days at a time.');
    expect(asked).toHaveLength(0);
  });

  test('the architect searches by role and sees no names', async ({ page }) => {
    await open(page, 'ClinicalArchitect');
    await expect(page.getByLabel('Person')).toBeHidden();
    await expect(page.getByLabel('Hospital code')).toBeVisible();
    await search(page);
    await expect(page.getByRole('columnheader', { name: 'Role' })).toBeVisible();
    await expect(page.getByText('Asha R')).toHaveCount(0);
  });

  test("a hospital's own admin has no choice of hospital", async ({ page }) => {
    await open(page, 'Admin', false);
    await expect(page.getByLabel('Hospital code')).toBeHidden();
    await search(page);
    await expect(page.getByRole('columnheader', { name: 'Hospital' })).toHaveCount(0);
  });

  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility findings, small text or sideways scroll, ${colorScheme}`, async ({
      page,
    }) => {
      await open(page, 'Admin');
      await search(page);
      await expect(page.getByText('6 rows, newest first')).toBeVisible();
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      if (process.env['SHOTS'])
        await page.screenshot({
          path: `${process.env['SHOTS']}/audit-${page.viewportSize()!.width}-${colorScheme}.png`,
        });
      const axe = new AxeBuilder({ page }).exclude('[data-testid="person"]');
      expect((await axe.analyze()).violations).toEqual([]);
      expect(await smallText(page.locator('th-audit-screen'))).toEqual([]);
      const wide = await page
        .locator('th-audit-screen')
        .evaluate((el) => el.scrollWidth - el.clientWidth);
      expect(wide).toBeLessThanOrEqual(0);
    });
});
