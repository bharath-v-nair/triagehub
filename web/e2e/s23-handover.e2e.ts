import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { ago, startClock } from './clock';
import { FakeApi, FakeHub, TEST_PIN, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';
import { setDark } from './theme';

/** S23 shift handover (ADR 0044): the sheet, sentences that a person ticks, approval, and a record that changed meanwhile. */
test.beforeEach(({ page }) => startClock(page));

const id = (n: number) => `01930000-0000-7000-8000-0000000002${String(n).padStart(2, '0')}`;
const fact = (o: Record<string, unknown>) => ({
  part: 'background',
  at: ago(90),
  freeText: false,
  ...o,
});

function draft(patch: Record<string, unknown> = {}) {
  return {
    areas: ['all'],
    preparedAt: ago(0),
    fingerprint: 'first',
    patients: [
      {
        arrivalId: id(1),
        token: '041',
        displayName: 'Demo Patient Lakshmi',
        ageYears: 62,
        sex: 'female',
        zone: 'red',
        arrivedAt: ago(150),
        facts: [
          fact({ id: 'T1', part: 'situation', label: 'Latest triage', text: 'Zone given: red' }),
          fact({
            id: 'C2',
            label: 'Complaint',
            text: 'Chest pain since 6 am, spreading to the left arm',
            freeText: true,
          }),
          fact({
            id: 'A1',
            label: 'Drug allergy',
            text: 'Penicillin, rash in 2019',
            freeText: true,
          }),
          fact({
            id: 'N1',
            label: "Doctor's note: cvs",
            text: 'No murmur. Repeat troponin due at 13:10. Cardiology informed.',
            at: ago(40),
            freeText: true,
          }),
          fact({
            id: 'M1',
            label: 'Given',
            text: 'Aspirin, 325 mg oral',
            at: ago(80),
            freeText: true,
          }),
          fact({
            id: 'V1',
            part: 'assessment',
            label: 'Latest vital signs',
            text: 'RR 22 /min, SpO2 95 %, HR 104 /min, BP systolic 148 mmHg',
          }),
          fact({
            id: 'D1',
            part: 'assessment',
            label: 'Provisional diagnosis',
            text: '?NSTEMI',
            at: ago(40),
            freeText: true,
          }),
        ],
        missing: ['temperatureC'],
        toDo: [
          { kind: 'retriage', at: ago(5), late: true },
          { kind: 'bed', at: ago(20), late: false },
        ],
        carried: [
          {
            id: id(31),
            arrivalId: id(1),
            text: 'Old ECG to be brought by the son',
            openedAt: ago(500),
          },
        ],
      },
      {
        arrivalId: id(2),
        token: '044',
        displayName: 'Demo Patient Rajan',
        ageYears: 35,
        sex: 'male',
        zone: 'green',
        arrivedAt: ago(60),
        facts: [
          fact({
            id: 'T1',
            part: 'situation',
            label: 'Latest triage',
            text: 'Zone given: green',
            at: ago(50),
          }),
          fact({
            id: 'C2',
            label: 'Complaint',
            text: 'Ankle sprain while playing',
            at: ago(50),
            freeText: true,
          }),
        ],
        missing: ['spo2', 'doctor_note'],
        toDo: [{ kind: 'doctor', at: ago(60), late: false }],
        carried: [],
      },
    ],
    left: [
      {
        id: id(32),
        arrivalId: id(9),
        token: '017',
        displayName: 'Demo Patient Suma',
        text: 'Blood culture report to the ward',
        openedAt: ago(600),
      },
    ],
    ...patch,
  };
}

const LINES = {
  callId: id(50),
  outcome: 'lines',
  lines: [
    { id: 'line1', part: 'background', source: 'N1', quote: 'Repeat troponin due at 13:10.' },
    { id: 'line2', part: 'background', source: 'N1', quote: 'Cardiology informed.' },
    { id: 'line4', part: 'background', source: 'A1', quote: 'Penicillin, rash in 2019' },
  ],
  removed: ['quote_not_found'],
  read: ['doctor_notes'],
  steps: 2,
};

async function open(page: Page, run: Record<string, unknown> = LINES) {
  const api = new FakeApi(sessionFor('Nurse', 'Asha R'));
  api.answers.set('GET /handover/draft', () => ({ status: 200, body: draft() }));
  api.answers.set(`POST /handover/patients/${id(1)}/lines`, () => ({ status: 200, body: run }));
  api.answers.set(`POST /handover/patients/${id(2)}/lines`, () => ({
    status: 200,
    body: { ...LINES, callId: id(51), lines: [], removed: [] },
  }));
  api.answers.set(`POST /ai/calls/${id(50)}/reviews`, () => ({ status: 204 }));
  api.answers.set('POST /handover/approve', () => ({ status: 201, body: { id: id(60) } }));
  api.answers.set('GET /handover/latest', () => {
    const d = draft();
    const [first, second] = d.patients;
    const plain = { note: null, lines: [], newItems: [], closedItems: [] };
    return {
      status: 200,
      body: {
        uncovered: [],
        sheets: [
          {
            id: id(60),
            areas: ['all'],
            approvedAt: ago(0),
            approverName: 'Asha R',
            content: {
              patients: [
                {
                  ...first,
                  ...plain,
                  note: 'Son waits outside.',
                  newItems: ['Call the lab at 13:10'],
                  closedItems: [id(31)],
                  lines: [
                    {
                      part: 'background',
                      source: 'N1',
                      quote: 'Cardiology informed.',
                      edited: null,
                    },
                  ],
                },
                { ...second, ...plain },
              ],
              left: d.left,
              closedLeft: [id(32)],
            },
          },
        ],
      },
    };
  });
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Handover' }).click();
  await page.getByRole('heading', { name: '2 patients to hand over' }).waitFor();
  return api;
}

const card = (page: Page, name: string) => page.getByRole('article', { name: new RegExp(name) });
const pick = (page: Page) => page.getByRole('button', { name: 'Pick sentences from the notes' });

test('a nurse ticks sentences, adds items and approves: only that is sent', async ({ page }) => {
  const api = await open(page);
  const lakshmi = card(page, 'Lakshmi');
  await expect(lakshmi.getByText('Not recorded: temperature')).toBeVisible();
  await expect(lakshmi.getByText(/Late:\s+Re-triage, due 11:55/)).toBeVisible();

  await pick(page).click();
  const troponin = lakshmi.getByRole('checkbox', { name: /Repeat troponin due/ });
  await expect(troponin).not.toBeChecked();
  await expect(lakshmi.getByText('1 sentence was not shown', { exact: false })).toBeVisible();
  await expect(card(page, 'Rajan').getByText('No sentence was picked.')).toBeVisible();
  await expect(pick(page)).toHaveCount(0);

  await troponin.check();
  await lakshmi.getByRole('checkbox', { name: /Cardiology informed/ }).check();
  await lakshmi.getByRole('button', { name: 'Edit: Cardiology informed.' }).click();
  await lakshmi.getByLabel(/^In your words/).fill('Cardiology comes at 14:00');
  await lakshmi.getByRole('button', { name: 'Done' }).click();
  await expect(lakshmi.getByRole('button', { name: /^Edit: Cardiology comes/ })).toBeFocused();
  await lakshmi.getByRole('checkbox', { name: /Old ECG/ }).check();
  await lakshmi.getByLabel(/^New open items/).fill('Call the lab at 13:10\n');
  await lakshmi.getByLabel('Note', { exact: true }).fill('Son waits outside.');
  await page.getByRole('checkbox', { name: /Blood culture report/ }).check();
  expect(api.sent('POST', '/handover/approve')).toHaveLength(0);
  await page.getByRole('button', { name: 'Approve handover' }).click();

  await expect(page.getByText('Handover approved.')).toBeVisible();
  await expect(page.getByRole('heading', { name: 'Last handover' })).toBeFocused();
  await expect(page.getByText(/approved by Asha R/)).toBeVisible();
  const sent = api.sent('POST', '/handover/approve')[0];
  expect(sent.headers['idempotency-key']).toBeTruthy();
  expect(sent.body).toEqual({
    areas: 'all',
    fingerprint: 'first',
    preparedAt: ago(0),
    patients: [
      {
        arrivalId: id(1),
        note: 'Son waits outside.',
        newItems: ['Call the lab at 13:10'],
        closedItems: [id(31)],
        lines: [
          {
            part: 'background',
            source: 'N1',
            quote: 'Repeat troponin due at 13:10.',
            edited: null,
          },
          {
            part: 'background',
            source: 'N1',
            quote: 'Cardiology informed.',
            edited: 'Cardiology comes at 14:00',
          },
        ],
      },
    ],
    closedLeft: [id(32)],
  });
  await expect
    .poll(() => api.sent('POST', `/ai/calls/${id(50)}/reviews`).map((r) => r.body))
    .toEqual([
      {
        fields: [
          { field: 'line1', decision: 'accepted' },
          { field: 'line2', decision: 'edited' },
          { field: 'line4', decision: 'rejected' },
        ],
      },
    ]);
});

test('a record that changed stops the approval, and what the person typed stays', async ({
  page,
}) => {
  const api = await open(page);
  await card(page, 'Lakshmi').getByLabel('Note', { exact: true }).fill('Son waits outside.');
  await card(page, 'Rajan')
    .getByLabel(/^New open items/)
    .fill('X-ray to be seen');
  const d = draft();
  const changed = { ...d.patients[0], facts: d.patients[0].facts.slice(1) };
  api.answers.set('GET /handover/draft', () => ({
    status: 200,
    body: draft({ fingerprint: 'second', patients: [changed] }),
  }));
  api.answers.set('POST /handover/approve', () => ({
    status: 409,
    body: { status: 409, code: 'records_changed', title: 'A record changed' },
  }));
  await page.getByRole('button', { name: 'Approve handover' }).click();

  await expect(page.getByRole('alert').filter({ hasText: 'not approved yet' })).toBeFocused();
  await expect(card(page, 'Lakshmi').getByText('Changed. Look again')).toBeVisible();
  await expect(card(page, 'Lakshmi').getByLabel('Note', { exact: true })).toHaveValue(
    'Son waits outside.',
  );
  await expect(
    page.getByText('044 Demo Patient Rajan is not on this sheet now. You had: X-ray to be seen'),
  ).toBeVisible();

  api.answers.set('POST /handover/approve', () => ({ status: 201, body: { id: id(60) } }));
  await page.getByRole('button', { name: 'Approve handover' }).click();
  await expect(page.getByText('Handover approved.')).toBeVisible();
  expect(api.sent('POST', '/handover/approve').at(-1)!.body).toMatchObject({
    fingerprint: 'second',
  });
});

test('with the assistant off, the sheet is the same and can be approved', async ({ page }) => {
  const api = await open(page, { ...LINES, callId: null, outcome: 'off', lines: [], removed: [] });
  await pick(page).click();
  await expect(
    page.getByText('The assistant is off here. The sheet is complete without it.'),
  ).toBeVisible();
  expect(api.sent('POST', `/handover/patients/${id(2)}/lines`)).toHaveLength(0);
  await page.getByRole('button', { name: 'Approve handover' }).click();
  await expect(page.getByText('Handover approved.')).toBeVisible();
});

test('leaving asks first when something was typed, and never when nothing was', async ({
  page,
}) => {
  await open(page);
  await page.getByRole('link', { name: 'Triage' }).click();
  await expect(page).toHaveURL(/\/triage/);
  await page.getByRole('link', { name: 'Handover' }).click();
  await card(page, 'Lakshmi').getByLabel('Note', { exact: true }).fill('x');
  page.once('dialog', (d) => void d.dismiss());
  await page.getByRole('link', { name: 'Triage' }).click();
  await expect(card(page, 'Lakshmi').getByLabel('Note', { exact: true })).toHaveValue('x');
});

test('ticks and words that come before the screen is drawn again are all kept and all sent', async ({
  page,
}) => {
  const api = await open(page);
  await pick(page).click();
  const lakshmi = card(page, 'Lakshmi');
  const troponin = lakshmi.getByRole('checkbox', { name: /Repeat troponin/ });
  const cardiology = lakshmi.getByRole('checkbox', { name: /Cardiology informed/ });
  const note = lakshmi.getByLabel('Note', { exact: true });
  await expect(troponin).not.toBeChecked();
  // One task: Angular cannot draw between these events. A busy tablet does the same to a quick nurse.
  await troponin.evaluate(
    (box: HTMLInputElement, [other, text]) => {
      box.click();
      (other as HTMLInputElement).click();
      (text as HTMLTextAreaElement).value = 'Son waits outside.';
      text!.dispatchEvent(new Event('input', { bubbles: true }));
    },
    [await cardiology.elementHandle(), await note.elementHandle()] as const,
  );
  await expect(note).toHaveValue('Son waits outside.');
  // The button stands only beside a sentence that is really kept; the box alone can look ticked.
  await expect(lakshmi.getByRole('button', { name: /^Edit: Repeat troponin/ })).toBeVisible();
  await expect(lakshmi.getByRole('button', { name: /^Edit: Cardiology informed/ })).toBeVisible();
  await expect(troponin).toBeChecked();
  await page.getByRole('button', { name: 'Approve handover' }).click();
  await expect(page.getByText('Handover approved.')).toBeVisible();
  const sent = JSON.stringify(api.sent('POST', '/handover/approve')[0].body);
  for (const words of ['Repeat troponin', 'Cardiology informed', 'Son waits outside.'])
    expect(sent).toContain(words);
});

test('after a lock and the PIN the same person finds the work again', async ({ page }) => {
  await open(page);
  await pick(page).click();
  const lakshmi = card(page, 'Lakshmi');
  await lakshmi.getByRole('checkbox', { name: /Repeat troponin/ }).check();
  await lakshmi.getByLabel('Note', { exact: true }).fill('Son waits outside.');
  await page.getByRole('button', { name: 'Lock / Switch user' }).click();
  await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
  await expect(page.getByText('Demo Patient Lakshmi')).toHaveCount(0);
  await page.getByRole('button', { name: /Asha R/ }).click();
  await page.getByRole('heading', { name: 'Enter your PIN' }).waitFor();
  await page.getByLabel('PIN', { exact: true }).fill(TEST_PIN);
  await page.getByRole('button', { name: 'Resume' }).click();
  await expect(lakshmi.getByLabel('Note', { exact: true })).toHaveValue('Son waits outside.');
  await expect(lakshmi.getByRole('checkbox', { name: /Repeat troponin/ })).toBeChecked();
});

test('nothing can be typed or switched while an approval is on its way', async ({ page }) => {
  await open(page);
  const { promise: wait, resolve: answer } = Promise.withResolvers<void>();
  await page.route('**/handover/approve', async (route) => {
    await wait;
    await route.fallback();
  });
  await page.getByRole('button', { name: 'Approve handover' }).click();
  await expect(page.getByRole('button', { name: 'Approving…' })).toBeDisabled();
  await expect(page.getByRole('button', { name: 'Last handover' })).toBeDisabled();
  await expect(page.locator('th-handover-patient').first()).toHaveAttribute('inert', '');
  answer();
  await expect(page.getByText('Handover approved.')).toBeVisible();
});

test('a run that failed can be asked again, and an unticked edit is not lost', async ({ page }) => {
  const api = await open(page, { ...LINES, outcome: 'unavailable', lines: [], removed: [] });
  const lakshmi = card(page, 'Lakshmi');
  await pick(page).click();
  await expect(lakshmi.getByText('the assistant did not answer', { exact: false })).toBeVisible();
  api.answers.set(`POST /handover/patients/${id(1)}/lines`, () => ({ status: 200, body: LINES }));
  await pick(page).click();
  await lakshmi.getByRole('checkbox', { name: /Cardiology informed/ }).check();
  await lakshmi.getByRole('button', { name: 'Edit: Cardiology informed.' }).click();
  await lakshmi.getByLabel(/^In your words/).fill('Cardiology comes at 14:00');
  await lakshmi.getByRole('button', { name: 'Done' }).click();
  const mine = lakshmi.getByRole('checkbox', { name: /Cardiology comes at 14:00/ });
  await mine.uncheck();
  await expect(page.getByText('AI sentences not ticked: 3.')).toBeVisible();
  await mine.check();
  await expect(lakshmi.getByText('Cardiology comes at 14:00')).toBeVisible();
});

test('no accessibility violation, no small text, no sideways scroll', async ({ page }) => {
  await open(page);
  const check = async () => {
    for (const dark of [true, false]) {
      await setDark(page, dark);
      const { violations } = await new AxeBuilder({ page })
        .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
        .analyze();
      const found = violations.flatMap((v) =>
        v.nodes
          .map((n) => `${v.id}: ${n.target.join(' ')}`)
          // The top bar's person button is the known exception of a11y.e2e.ts.
          .filter((t) => !/^label-content-name-mismatch: .*data-testid="person"/.test(t)),
      );
      expect(found).toEqual([]);
    }
    expect(await smallText(page.locator('th-handover-screen'))).toEqual([]);
    expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(
      true,
    );
  };
  await pick(page).click();
  const lakshmi = card(page, 'Lakshmi');
  await lakshmi.getByRole('checkbox', { name: /Repeat troponin/ }).check();
  await lakshmi.getByRole('checkbox', { name: /Cardiology informed/ }).check();
  await lakshmi.getByRole('button', { name: 'Edit: Cardiology informed.' }).click();
  await check();
  const shots = process.env['SHOTS'];
  const shoot = async (name: string) => {
    if (!shots) return;
    for (const theme of ['light', 'dark']) {
      await page.evaluate(
        (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
        theme,
      );
      await page.screenshot({ path: `${shots}/${name}-${theme}.png` });
    }
    await page.evaluate(() => document.documentElement.classList.remove('dark'));
  };
  await shoot('new');
  await page.getByRole('button', { name: 'Last handover' }).click();
  await page.getByText(/approved by Asha R/).waitFor();
  await check();
  await shoot('last');
});
