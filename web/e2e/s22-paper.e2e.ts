import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { ITEMS } from '../src/app/features/paper/form-items';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

/** S22 paper forms of the control period (ADR 0045): keyed by keyboard, entered again blind, settled from the paper. */
const id = (n: number) => `01930000-0000-7000-8000-0000000001${String(n).padStart(2, '0')}`;
const values = {
  day: '2026-08-03',
  examinedAt: '2026-08-03T04:42:00Z',
  ageMonths: 480,
  sex: 'male',
  spo2: 98,
  ticked: ['headache'],
  zone: 'yellow',
};

function list() {
  const form = (n: number, o: Record<string, unknown>) => ({
    id: id(n),
    formNo: `MCH-${100 + n}`,
    day: '2026-08-03',
    status: 'entered',
    zone: 'yellow',
    ruleZone: 'yellow',
    enteredBy: 'Test DEO',
    enteredAt: '2026-11-03T05:30:00Z',
    mine: true,
    outsidePeriod: false,
    ...o,
  });
  const hidden = { status: 'waiting', day: null, zone: null, ruleZone: null };
  return {
    period: { from: '2026-07-01', to: '2026-09-30' },
    counts: { entered: 2, waiting: 2, matched: 1, differs: 1, settled: 1 },
    forms: [
      form(1, { ...hidden, mine: false, enteredBy: 'Shabna T' }),
      form(2, hidden),
      form(3, { status: 'differs', mine: false, enteredBy: 'Shabna T' }),
      form(4, { zone: null, ruleZone: 'incomplete' }),
      form(5, { ruleZone: 'red' }),
      form(6, { status: 'matched', zone: 'green', ruleZone: 'green' }),
      form(7, {
        status: 'settled',
        day: '2026-10-03',
        outsidePeriod: true,
        zone: 'red',
        ruleZone: 'red',
      }),
    ],
  };
}

async function open(page: Page, patch: Record<string, unknown> = {}) {
  const api = new FakeApi({ ...sessionFor('DEO', 'Test DEO'), deviceKind: 'desk' });
  api.answers.set('GET /paper/forms', () => ({ status: 200, body: { ...list(), ...patch } }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Paper forms' }).click();
  await page.getByRole('heading', { name: /^Forms of|^No paper/ }).waitFor();
  return api;
}

const row = (page: Page, no: string) => page.getByRole('row').filter({ hasText: no });

test('a form is keyed in without the mouse, and the next one starts at the number', async ({
  page,
}) => {
  const api = await open(page);
  api.answers.set('POST /paper/forms', () => ({
    status: 201,
    body: { id: id(9), status: 'waiting', writtenZone: 'yellow', ruleZone: 'yellow' },
  }));
  await page.getByRole('button', { name: 'Key in a form' }).click();
  const number = page.getByLabel(/^Form number/);
  await expect(number).toBeFocused();
  await page.keyboard.type('mch-200');
  await page.getByLabel('Date', { exact: true }).fill('2026-08-03');
  await page.getByRole('textbox', { name: 'Age' }).fill('40');
  await page.getByLabel('Sex', { exact: true }).selectOption('male');
  await page.getByLabel('Time of examination', { exact: true }).fill('10:12');
  await page.getByLabel(/^SpO₂/).fill('98');
  await page.getByLabel('Find a box').focus();
  await page.keyboard.type('headache');
  await page.keyboard.press('Enter');
  await page.keyboard.type('chest p');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('checkbox', { name: 'Chest pain', exact: true })).toBeChecked();
  await expect(page.getByText('2 ticked')).toBeVisible();
  await page.getByLabel('Zone on the form').selectOption('yellow');
  await page.keyboard.press('Tab');
  await page.getByRole('button', { name: 'Save, next form' }).press('Enter');

  await expect(page.getByText('Form MCH-200 saved. Another person keys it again.')).toBeVisible();
  await expect(number).toBeFocused();
  await expect(number).toHaveValue('');
  await expect(page.getByLabel('Date', { exact: true })).toHaveValue('2026-08-03');
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('');
  expect(api.sent('POST', '/paper/forms')[0].body).toEqual({
    formNo: 'MCH-200',
    otherPatient: false,
    values: {
      day: '2026-08-03',
      ageMonths: 480,
      sex: 'male',
      examinedAt: '2026-08-03T10:12:00+05:30',
      spo2: 98,
      ticked: ['chest_pain', 'headache'],
      zone: 'yellow',
    },
  });
});

test('a form with the same content is saved only when a person says it is another patient', async ({
  page,
}) => {
  const api = await open(page);
  const same = () => ({
    status: 409,
    body: {
      code: 'same_content',
      title: 'Form MCH-101 says exactly the same. Check that this is another patient.',
      status: 409,
    },
  });
  api.answers.set('POST /paper/forms', same);
  await page.getByRole('button', { name: 'Key in a form' }).click();
  await page.getByLabel(/^Form number/).fill('5');
  await page.getByLabel('Date', { exact: true }).fill('2026-08-03');
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect(page.getByRole('alert')).toContainText('says exactly the same');
  const saved = () => ({ status: 201, body: { id: id(9), status: 'entered' } });
  // A change after the warning is checked again: the old values can no longer be sent.
  const other = page.getByRole('button', { name: 'It is another patient: save' });
  await page.getByLabel(/^SpO₂/).fill('89');
  await expect(other).toHaveCount(0);
  api.answers.set('POST /paper/forms', same);
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect(other).toBeVisible();
  api.answers.set('POST /paper/forms', saved);
  await other.click();
  await expect(page.getByText('Form 5 saved.')).toBeVisible();
  expect(api.sent('POST', '/paper/forms').at(-1)!.body).toEqual({
    formNo: '5',
    otherPatient: true,
    values: { day: '2026-08-03', spo2: 89 },
  });
});

test('a waiting form shows nothing of the first entry, and only another person gets the button', async ({
  page,
}) => {
  const api = await open(page);
  await expect(row(page, 'MCH-101')).toContainText('Hidden until the second entry');
  await expect(row(page, 'MCH-102').getByRole('button')).toHaveCount(0);
  api.answers.set(`POST /paper/forms/${id(1)}/second`, () => ({
    status: 200,
    body: { id: id(1), status: 'differs', differs: ['spo2'] },
  }));
  await page.getByRole('button', { name: 'Second entry for form MCH-101' }).click();
  await expect(page.getByLabel(/^Form number/)).toHaveCount(0);
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('');
  await page.getByLabel('Date', { exact: true }).fill('2026-08-03');
  await page.getByRole('button', { name: 'Save second entry' }).click();
  await expect(page.getByText('Form MCH-101: the entries differ.')).toBeVisible();
  expect(api.sent('POST', `/paper/forms/${id(1)}/second`)[0].body).toEqual({
    values: { day: '2026-08-03' },
  });
  expect(api.sent('GET', `/paper/forms/${id(1)}`)).toHaveLength(0);
});

test('a difference is settled field by field with a reason, and the rest stays closed', async ({
  page,
}) => {
  const api = await open(page);
  await openSettle(page, api);
  // Neither entry is filled in for the person: each difference needs an answer from the paper.
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('');
  await page.getByRole('button', { name: 'Settle', exact: true }).click();
  await expect(page.getByText('Say what the paper says for: SpO₂, Ticked boxes.')).toBeVisible();
  await expect(page.getByLabel(/^RR/)).toBeDisabled();
  await page.getByRole('button', { name: 'Use this: first entry, SpO₂' }).click();
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('98');
  await page.getByRole('button', { name: 'Blank on the paper: Ticked boxes' }).click();
  await expect(page.getByRole('button', { name: 'Chosen: first entry, SpO₂' })).toBeVisible();
  await page.getByRole('button', { name: 'Settle', exact: true }).click();
  await expect(page.getByText('Choose why the entries differ.')).toBeVisible();
  await page.getByLabel(/^Why did they differ/).selectOption('misread');
  await page.getByRole('button', { name: 'Settle', exact: true }).click();
  await expect(page.getByText('Form MCH-103 settled.')).toBeVisible();
  expect(api.sent('POST', `/paper/forms/${id(3)}/settle`)[0].body).toMatchObject({
    reason: 'misread',
    values: { ...values, spo2: 98, ticked: null },
  });
});

test('Enter goes to the next field and never sends a half-filled form', async ({ page }) => {
  const api = await open(page);
  await page.getByRole('button', { name: 'Key in a form' }).click();
  await page.getByLabel(/^Form number/).fill('7');
  await page.getByLabel('Date', { exact: true }).fill('2026-08-03');
  await page.getByLabel(/^RR/).fill('18');
  await page.keyboard.press('Enter');
  await expect(page.getByLabel(/^SpO₂/)).toBeFocused();
  // Nearly the same words: the arrow key takes the second one, and Enter never unticks.
  const find = page.getByLabel('Find a box');
  await find.fill('5 stairs');
  await page.keyboard.press('ArrowDown');
  await page.keyboard.press('Enter');
  await find.fill('headache');
  await page.keyboard.press('Enter');
  await find.fill('headache');
  await page.keyboard.press('Enter');
  await expect(page.getByRole('list', { name: 'Ticked so far' }).getByRole('listitem')).toHaveCount(
    2,
  );
  expect(api.sent('POST', '/paper/forms')).toHaveLength(0);
  await page.getByRole('button', { name: 'Cancel' }).click();
  await expect(page.getByText('Leave this form? Nothing of it is saved.')).toBeVisible();
  await page.getByRole('button', { name: 'Stay' }).click();
  await page.keyboard.press('Control+Enter');
  await expect.poll(() => api.sent('POST', '/paper/forms').length).toBe(1);
});

test('the boxes on the screen are the boxes that the server accepts', () => {
  const server = readFileSync(
    resolve(__dirname, '../../src/Modules/Paper/Internal/FormItems.cs'),
    'utf8',
  );
  expect([...ITEMS].sort()).toEqual(
    [...server.matchAll(/^\s*"([a-z0-9_]+)"/gm)].map((m) => m[1]).sort(),
  );
});

test('a hospital with no paper period has nothing to key in', async ({ page }) => {
  await open(page, { period: null, counts: {}, forms: [] });
  await expect(page.getByText('has no paper period in the study plan')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Key in a form' })).toHaveCount(0);
});

test('list, form and settling pass the accessibility check, with no small text and no sideways scroll', async ({
  page,
}) => {
  const api = await open(page);
  const check = async () => {
    // The top bar's person button is the known exception of a11y.e2e.ts: initials on a tablet, the full sentence as its name.
    const { violations } = await new AxeBuilder({ page })
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze();
    const found = violations.flatMap((v) =>
      v.nodes
        .map((n) => `${v.id}: ${n.target.join(' ')}`)
        .filter((t) => !/^label-content-name-mismatch: .*data-testid="person"/.test(t)),
    );
    expect(found).toEqual([]);
    expect(await smallText(page.locator('th-paper-screen'))).toEqual([]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
      true,
    );
  };
  await check();
  await page.getByRole('button', { name: 'Key in a form' }).click();
  await check();
  await page.getByRole('button', { name: 'Cancel' }).click();
  await openSettle(page, api);
  await check();
});

test('screenshots for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  const api = await open(page);
  const shot = async (name: string) => {
    await page.addStyleTag({ content: '*{transition:none!important}' });
    for (const theme of ['light', 'dark']) {
      await page.evaluate(
        (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
        theme,
      );
      await page.screenshot({
        path: `${process.env['SHOTS']}/s22-${name}-${theme}-${page.viewportSize()!.width}.png`,
      });
    }
  };
  await shot('list');
  await page.getByRole('button', { name: 'Key in a form' }).click();
  await page.getByLabel('Find a box').fill('fever');
  await shot('form');
  await page.getByRole('button', { name: 'Cancel' }).click();
  await page.getByRole('button', { name: 'Leave' }).click();
  await openSettle(page, api);
  await shot('settle');
});

async function openSettle(page: Page, api: FakeApi) {
  const entry = (kind: string, o: object, enteredBy: string) => ({
    kind,
    values: { ...values, ...o },
    ruleZone: 'yellow',
    differs: kind === 'second' ? ['spo2', 'ticked'] : [],
    reason: null,
    enteredBy,
    enteredAt: '2026-11-03T05:30:00Z',
  });
  api.answers.set(`GET /paper/forms/${id(3)}`, () => ({
    status: 200,
    body: {
      id: id(3),
      formNo: 'MCH-103',
      status: 'differs',
      canSettle: true,
      entries: [
        entry('first', {}, 'Shabna T'),
        entry('second', { spo2: 89, ticked: ['headache', 'fever'] }, 'Test DEO'),
      ],
    },
  }));
  api.answers.set(`POST /paper/forms/${id(3)}/settle`, () => ({
    status: 200,
    body: { id: id(3), status: 'settled' },
  }));
  await page.getByRole('button', { name: 'Settle form MCH-103' }).click();
  await page.getByRole('heading', { name: 'Settle form MCH-103' }).waitFor();
}
