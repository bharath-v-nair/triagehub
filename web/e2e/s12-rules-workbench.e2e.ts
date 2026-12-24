import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

/** S12 rules workbench (ADR 0035), on the real rule set and the real golden cases. */
const file = (path: string) =>
  JSON.parse(readFileSync(join(__dirname, '../../rules', path), 'utf8'));
const V2 = '01930000-0010-7000-8000-000000000002';
const DRAFT = '01930000-0010-7000-8000-000000000003';
const SPO2 = 'spo2_less_than_95_percent';

/* eslint-disable @typescript-eslint/no-explicit-any */
function version(id: string, spo2 = 95): any {
  const definition = file('v2/rule-set.json');
  const golden = file('golden/v2-cases.json');
  const rule = definition.rules.find((r: any) => r.id === SPO2);
  rule.condition = JSON.parse(
    JSON.stringify(rule.condition).replace('"spo2"},95]', `"spo2"},${spo2}]`),
  );
  if (spo2 !== 95) rule.label = `SpO2 <${spo2}%`;
  return {
    id,
    versionNo: id === V2 ? 2 : 3,
    definition,
    rules: definition.rules.map((r: any) => ({
      ...r,
      zone: r.zone ?? null,
      condition: undefined,
      reason: r.id === SPO2 && spo2 !== 95 ? 'Newer evidence' : null,
      limits: r.id === SPO2 ? [{ index: 0, input: 'spo2', operator: '<', value: spo2 }] : [],
    })),
    cases: golden.cases.map((c: any) => {
      const inputs = { ...golden.bases[c.base], ...c.set };
      for (const k of c.omit ?? []) delete inputs[k];
      return {
        id: c.id,
        title: c.title,
        inputs,
        suggestion: c.expect.suggestion,
        firedRules: c.expect.firedRules,
        screenItems: c.expect.screenItems ?? null,
        alerts: c.expect.alerts ?? null,
        reason: null,
      };
    }),
  };
}

async function open(page: Page, o: { role?: string; draft?: object | null; spo2?: number } = {}) {
  const role = o.role ?? 'ClinicalArchitect';
  const api = new FakeApi({ ...sessionFor(role, `Test ${role}`), deviceKind: 'laptop' });
  const v2 = {
    id: V2,
    versionNo: 2,
    status: 'published',
    publishedAt: '2026-11-08T18:30:00Z',
    sitesInEffect: 7,
    author: null,
    signedBy: null,
    goldenCases: null,
  };
  const state = {
    list: {
      versions: [v2],
      canWrite: role === 'ClinicalArchitect',
      draft:
        o.draft === null
          ? null
          : {
              id: DRAFT,
              versionNo: 3,
              basedOn: V2,
              status: 'editing',
              author: 'Architect central',
              createdAt: '2026-12-10T05:00:00Z',
              revision: 4,
              returnNote: null,
              mine: role === 'ClinicalArchitect',
              ...o.draft,
            },
    },
    draft: version(DRAFT, o.spo2),
  };
  const base = version(V2);
  api.answers.set('GET /rules/versions', () => ({ status: 200, body: state.list }));
  api.answers.set(`GET /rules/versions/${V2}`, () => ({ status: 200, body: base }));
  api.answers.set(`GET /rules/versions/${DRAFT}`, () => ({ status: 200, body: state.draft }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Rules' }).click();
  await page.getByRole('heading', { name: 'What changes' }).waitFor();
  return { api, state };
}

const axe = async (page: Page) =>
  (
    await new AxeBuilder({ page })
      .include('th-workbench-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze()
  ).violations.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`);

const cases = (page: Page) => page.locator('[data-cases]');

test('a limit is changed by keyboard; the label must follow and the golden cases answer at once', async ({
  page,
}) => {
  const { api, state } = await open(page);
  await expect(cases(page)).toContainText('All 393 cases give the expected result.');
  await page.getByRole('searchbox', { name: 'Find a rule' }).fill('SpO2 <95');
  await page.getByRole('button', { name: 'Edit SpO2 <95%' }).press('Enter');
  await expect(page.getByRole('heading', { name: 'Change this rule' })).toBeFocused();
  const save = page.getByRole('button', { name: 'Save in draft' });
  await page.getByLabel('SpO2 below').fill('90');
  await expect(page.getByText('The label must name the limits as they are now.')).toBeVisible();
  await save.press('Enter');
  expect(api.sent('PUT', `/rules/draft/rules/${SPO2}`)).toHaveLength(0);
  await page.getByLabel('Label, as the nurse reads it').fill('SpO2 <90%');
  await page.getByLabel('Reason for the change').fill('Newer evidence');
  expect(await axe(page)).toEqual([]);
  api.answers.set(`PUT /rules/draft/rules/${SPO2}`, () => {
    state.draft = version(DRAFT, 90);
    return { status: 204, body: null };
  });
  await save.press('Enter');
  await expect(page.locator('[data-changes]')).toContainText('SpO2 below 95 → 90');
  expect(api.sent('PUT', `/rules/draft/rules/${SPO2}`)[0].body).toEqual({
    limits: [{ index: 0, value: 90 }],
    zone: 'red',
    label: 'SpO2 <90%',
    reason: 'Newer evidence',
  });
  await expect(cases(page)).toContainText('another result than expected');
  await expect(cases(page).getByText('Less urgent').first()).toBeVisible();
  const send = page.getByRole('button', { name: 'Send for sign-off' });
  await expect(send).toHaveAttribute('aria-disabled', 'true');
  await expect(page.getByText('Every golden case must be green first.')).toBeVisible();
  expect(await axe(page)).toEqual([]);
});

test('a new expected result needs a reason, case by case', async ({ page }) => {
  const { api } = await open(page, { spo2: 90 });
  const accept = cases(page).getByRole('button', { name: /^Accept the new result/ });
  const id = (await accept.count()) > 0;
  expect(id).toBe(true);
  await expect(accept.first()).toHaveAttribute('aria-disabled', 'true');
  await page.getByLabel('If the new result is right, why?').fill('Newer evidence');
  await accept.first().click();
  await expect
    .poll(() => api.received.filter((c) => c.path.includes('/rules/draft/cases/')).length)
    .toBe(1);
});

test('the author cannot sign; a second person can, and only with every case green', async ({
  page,
}) => {
  const { api, state } = await open(page, {
    role: 'PI',
    spo2: 90,
    draft: { status: 'submitted' },
  });
  const sign = page.getByRole('button', { name: 'Sign and publish version 3' });
  await expect(sign).toHaveAttribute('aria-disabled', 'true');
  await expect(page.getByRole('button', { name: /^Edit / })).toHaveCount(0);

  // The author accepted the results: the signer sees each one, the less urgent marked.
  const base = version(V2);
  const draft = version(DRAFT, 90);
  for (const c of draft.cases)
    if (c.firedRules.includes(SPO2) && c.inputs.spo2 >= 90) {
      c.firedRules = c.firedRules.filter((r: string) => r !== SPO2);
      if (
        !c.firedRules.some((r: string) => base.rules.find((x: any) => x.id === r)?.zone === 'red')
      )
        c.suggestion = 'yellow';
      c.reason = 'Newer evidence';
    }
  state.draft = draft;
  await page.reload();
  await expect(page.locator('[data-accepted]')).toContainText('Reason: Newer evidence');
  api.answers.set('POST /rules/draft/sign-off', () => ({
    status: 409,
    body: { code: 'golden_cases_failed', title: '2 golden cases fail on the server', status: 409 },
  }));
  await page.getByLabel('What must change').fill('Split this change');
  await page.getByRole('button', { name: 'Send back' }).click();
  await expect(page.getByText('2 golden cases fail on the server.')).toBeVisible();
  expect(api.sent('POST', '/rules/draft/sign-off')[0].body).toEqual({
    decision: 'return',
    note: 'Split this change',
    draftId: DRAFT,
    revision: 4,
  });
  await page.getByLabel('From').selectOption({ label: 'Version 3 draft' });
  await expect(sign).toHaveAttribute('aria-disabled', 'true'); // nothing to read, nothing to sign
});

test('a change no golden case tests says so, and a discard asks first', async ({ page }) => {
  const { api } = await open(page, { spo2: 94.9 });
  await expect(cases(page)).toContainText('All 393 cases give the expected result.');
  await expect(page.locator('[data-changes]')).toContainText('No golden case tests this change');
  await page.getByRole('button', { name: 'Discard draft' }).click();
  expect(api.sent('DELETE', '/rules/draft')).toHaveLength(0);
  await page.getByRole('button', { name: 'Keep draft' }).click();
  await expect(page.getByRole('button', { name: 'Discard draft' })).toBeVisible();
});

test('without a draft the architect starts one; versions show who signed and where they run', async ({
  page,
}) => {
  const { api } = await open(page, { draft: null });
  await expect(page.getByRole('heading', { name: 'Version 2 is the newest' })).toBeVisible();
  await expect(page.getByRole('row', { name: /^2 / })).toContainText('Delivered with the software');
  await expect(page.getByRole('button', { name: /^Edit / })).toHaveCount(0);
  api.answers.set('POST /rules/draft', () => ({ status: 201, body: { id: DRAFT } }));
  await page.getByRole('button', { name: 'Start version 3' }).click();
  await expect(page.getByText('Draft started.')).toBeVisible();
  expect(await smallText(page.locator('th-workbench-screen'))).toEqual([]);
  await page.evaluate(() => document.documentElement.classList.add('dark'));
  expect(await axe(page)).toEqual([]);
  const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(over).toBeLessThanOrEqual(0);
});

test('screenshots for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  await open(page, { spo2: 90 });
  await page.getByRole('button', { name: 'Edit SpO2 <90%' }).click();
  for (const theme of ['light', 'dark']) {
    await page.evaluate(
      (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
      theme,
    );
    await page.screenshot({
      path: `${process.env['SHOTS']}/s12-${theme}-${page.viewportSize()!.width}.png`,
      fullPage: true,
    });
  }
});
