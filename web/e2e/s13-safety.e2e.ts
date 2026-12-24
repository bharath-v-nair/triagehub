import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import type { components } from '../src/app/core/api/schema';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { smallText } from './text-size';

type Schemas = components['schemas'];

/** S13 safety review (ADR 0041), with made-up cases: from a sign to a question, a finding and a closed case. */
const at = '2026-12-08T05:30:00Z';
const one = (
  n: number,
  kind: Schemas['SafetyKind'],
  sign: Schemas['SafetyCase']['sign'],
  siteCode: string,
  facts: Schemas['SafetyCase']['facts'],
  status: Schemas['SafetyStatus'] = 'open',
): Schemas['SafetyCase'] => ({
  id: `00000000-0000-7000-8000-00000000000${n}`,
  kind,
  sign,
  siteCode,
  occurredAt: at,
  foundAt: '2026-12-09T06:00:00Z',
  facts: { token: `10${n}`, day: '2026-12-08', role: 'Nurse', ...facts },
  status,
  notes: 0,
});
const CASES = [
  one(1, 'under_triage', 'green_then_icu', 'S01', { given: 'green', rules: 'green', minutes: 214 }),
  one(2, 'red_lowered', 'red_lowered', 'S03', { given: 'yellow', rules: 'red', reason: null }),
  one(3, 'long_delay', 'late_doctor', 'S02', {
    given: 'yellow',
    rules: 'yellow',
    minutes: 96,
    target: 30,
    seen: true,
  }),
  one(4, 'incident', 'zone_conflict', 'S01', { held: 'red' }, 'reviewing'),
];

async function open(page: Page) {
  const api = new FakeApi({
    ...sessionFor('ClinicalArchitect', 'Dr Meera S'),
    deviceKind: 'laptop',
  });
  api.signedIn = api.account;
  const cases = structuredClone(CASES);
  const notes: Schemas['SafetyCaseDetail']['notes'] = [];
  api.answers.set('GET /safety/cases', () => ({
    status: 200,
    body: { more: false, cases: cases.filter((c) => c.status !== 'closed') },
  }));
  api.answers.set('GET /safety/trend', () => ({
    status: 200,
    body: {
      notClosed: { red_lowered: 1, no_reason: 0, under_triage: 1, long_delay: 1, incident: 1 },
      weeks: Array.from({ length: 12 }, (_, i) =>
        new Date(Date.UTC(2026, 8, 21 + 7 * i)).toISOString().slice(0, 10),
      ),
      sites: Array.from({ length: 7 }, (_, s) => ({
        code: `S0${s + 1}`,
        arrivals: Array.from({ length: 12 }, (_, i) => (i === 11 && s === 6 ? 12 : 60 + s * 5)),
        cases: Array.from({ length: 12 }, (_, i) => (i * 5 + s * 3) % 13),
      })),
    } satisfies Schemas['SafetyTrend'],
  }));
  for (const c of cases) {
    api.answers.set(`GET /safety/cases/${c.id}`, () => ({
      status: 200,
      body: { case: c, notes: c.id === cases[0].id ? notes : [] },
    }));
  }
  let conflict = false;
  api.answers.set(`POST /safety/cases/${cases[0].id}/notes`, () => {
    if (conflict) {
      conflict = false;
      notes.push({
        id: 77,
        kind: 'comment',
        finding: null,
        text: 'The probe was new',
        person: 'Dr Ravi N',
        at,
      });
      return {
        status: 409,
        body: {
          code: 'case_changed',
          title: 'Someone wrote about this case since you opened it. Read that first',
        },
      };
    }
    const sent = api.sent('POST', `/safety/cases/${cases[0].id}/notes`).at(-1)!
      .body as Schemas['WriteSafetyNote'];
    notes.push({
      id: notes.length + 1,
      kind: sent.kind,
      finding: sent.finding ?? null,
      text: sent.text ?? null,
      person: 'Dr Meera S',
      at,
    });
    if (sent.kind !== 'comment')
      cases[0].status = sent.kind === 'reopened' ? 'open' : (sent.kind as 'reviewing' | 'closed');
    return { status: 204 };
  });
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  await page.getByRole('link', { name: 'Safety' }).click();
  await expect(
    page.getByRole('heading', { name: 'Safety cases by week, long delays left out' }),
  ).toBeVisible();
  return { api, cross: () => (conflict = true) };
}
const list = (page: Page) => page.getByRole('region', { name: 'Cases', exact: true });

test.describe('S13 safety review', () => {
  test('a reviewer takes up a case and closes it with a finding', async ({ page }) => {
    const { api } = await open(page);
    await list(page)
      .getByRole('button', { name: /Possible under-triage/ })
      .click();
    await expect(page.getByRole('heading', { name: 'Possible under-triage' })).toBeFocused();
    await expect(page.locator('.fact')).toHaveText(
      'First zone Green. Admitted to intensive care 3 h 34 after arrival.',
    );
    await page.getByRole('button', { name: 'Take into review' }).click();
    await expect(page.getByText('Taken into review')).toBeVisible();

    const close = page.getByRole('button', { name: 'Close the case' });
    await page.getByLabel('What you found').fill('Low SpO₂ was read as a loose probe');
    await close.click();
    await expect(page.getByRole('alert')).toHaveText(/Choose a finding/);
    await page.getByLabel('Finding').selectOption('Staff need training');
    await close.click();
    await expect(page.getByText('Closed: staff need training')).toBeVisible();
    await expect(page.getByLabel('What you found')).toHaveValue('');
    await expect(page.getByRole('button', { name: 'Open the case again' })).toBeVisible();
    // It left the list of cases that are not closed.
    await expect(list(page).getByRole('button')).toHaveCount(3);
    const sent = api.sent('POST', `/safety/cases/${CASES[0].id}/notes`).map((r) => r.body);
    expect(sent).toEqual([
      { kind: 'reviewing', after: null },
      {
        kind: 'closed',
        after: 1,
        finding: 'training',
        text: 'Low SpO₂ was read as a loose probe',
      },
    ]);
  });

  test('a note on an older view is refused and the text stays in the box', async ({ page }) => {
    const { cross } = await open(page);
    await list(page)
      .getByRole('button', { name: /Possible under-triage/ })
      .click();
    cross();
    await page.getByLabel('What you found').fill('Same as last week');
    await page.getByRole('button', { name: 'Add as a comment' }).click();
    await expect(page.getByRole('alert')).toHaveText(/Someone wrote about this case/);
    await expect(page.getByLabel('What you found')).toHaveValue('Same as last week');
    // The other person's note is there to read, and the same text can go out again.
    await expect(page.getByText('The probe was new')).toBeVisible();
    await page.getByRole('button', { name: 'Add as a comment' }).click();
    await expect(page.getByText('Same as last week')).toBeVisible();
    await expect(page.getByLabel('What you found')).toHaveValue('');
  });

  test('an incident needs a hospital, a hazard and what happened', async ({ page }) => {
    const { api } = await open(page);
    api.answers.set('POST /safety/cases', () => ({ status: 204 }));
    await page.getByRole('button', { name: 'Report an incident' }).click();
    const form = page.getByRole('region', { name: 'Report an incident' });
    await form.getByRole('button', { name: 'Save the incident' }).click();
    await expect(page.getByRole('alert')).toHaveText(/Fill in the hospital/);
    await form.getByLabel('Hospital').selectOption('S04');
    await form.getByLabel('Hazard').selectOption('H5 Re-triage not done');
    await form.getByLabel('What happened').fill('The re-triage list was not open');
    await form.getByRole('button', { name: 'Save the incident' }).click();
    await expect.poll(() => api.sent('POST', '/safety/cases')).toHaveLength(1);
    expect(api.sent('POST', '/safety/cases')[0].body).toMatchObject({
      siteCode: 'S04',
      hazard: 'H5',
      text: 'The re-triage list was not open',
    });
  });

  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility findings, small text or sideways scroll, ${colorScheme}`, async ({
      page,
    }) => {
      await open(page);
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      const check = async (name: string) => {
        if (process.env['SHOTS'])
          await page.screenshot({
            path: `${process.env['SHOTS']}/safety-${name}-${page.viewportSize()!.width}-${colorScheme}.png`,
          });
        // The top bar's person button, excused in a11y.e2e.ts: its name says more than the initials on it.
        const axe = new AxeBuilder({ page }).exclude('[data-testid="person"]');
        expect((await axe.analyze()).violations).toEqual([]);
        expect(await smallText(page.locator('th-safety-screen'))).toEqual([]);
        const wide = await page.evaluate(
          () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
        );
        expect(wide).toBeLessThanOrEqual(0);
      };
      await check('trend');
      await list(page)
        .getByRole('button', { name: /Red lowered/ })
        .click();
      await expect(page.getByRole('heading', { name: 'Red lowered' })).toBeVisible();
      await check('case');
      await page.getByRole('button', { name: 'Report an incident' }).click();
      await check('incident');
    });
});
