import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { type FakeApi, activeRules, collectConsole, fakeApiFor, outbox, signIn } from './fake-api';

type Case = Record<string, unknown> & {
  id: string;
  token: string;
  inputs: Record<string, unknown>;
};
/** The practice patients the server holds, answers included. */
const CASES = JSON.parse(
  readFileSync(resolve(__dirname, '../../src/Modules/Trial/Internal/Practice/cases.json'), 'utf8'),
) as Case[];

/** The names of the items on the form, as the rules in effect give them. */
const LABELS = new Map(
  (activeRules()['rules'] as { id: string; label: string }[]).map((r) => [r.id, r.label]),
);

const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/s17-${name}-${test.info().project.name}.png` })
    : Promise.resolve();

async function training(
  page: Page,
  role: string,
  passed: string[] = [],
  lastCheck: unknown = null,
) {
  const api = await fakeApiFor(page, role);
  api.answers.set('GET /training/practice', () => ({
    status: 200,
    body: {
      cases:
        role === 'DEO'
          ? []
          : CASES.map((c) => ({ ...c, inputs: undefined, passed: passed.includes(c.id) })),
      lastCheck,
      canCheck: true,
    },
  }));
  await signIn(page);
  await page
    .getByRole('navigation', { name: 'Screens' })
    .getByRole('link', { name: 'Training' })
    .click();
  await expect(page).toHaveURL(/\/training$/);
  return api;
}

/** Fills the form with the case as given; `patch` enters one reading differently. */
async function fill(page: Page, id: string, patch: Record<string, string> = {}): Promise<void> {
  const i = CASES.find((c) => c.id === id)!.inputs;
  const readings: Record<string, string> = {
    'Resp. rate (/min)': String(i['respiratoryRate']),
    'SpO2 (%)': String(i['spo2']),
    'Pulse (/min)': String(i['heartRate']),
    'Systolic BP (mmHg)': String(i['systolicBp']),
    'Diastolic BP (mmHg)': String(i['diastolicBp']),
    'Temperature (°F)': ((Number(i['temperatureC']) * 9) / 5 + 32).toFixed(1),
    ...patch,
  };
  if (i['pregnancy'] === 'pregnant') {
    await page
      .getByRole('radiogroup', { name: 'Pregnant' })
      .getByRole('radio', { name: 'Yes' })
      .click();
    readings['Fetal heart rate (/min)'] = String(i['fetalHeartRate']);
  }
  await page.getByRole('radio', { name: 'Patent airway' }).click();
  for (const [label, value] of Object.entries(readings))
    await page.getByLabel(label, { exact: true }).fill(value);
  await page.getByRole('radio', { name: 'Alert', exact: true }).click();
  await page
    .getByRole('radiogroup', { name: 'GCS (3–15)' })
    .getByRole('radio', { name: String(i['gcs']), exact: true })
    .click();
  for (const item of [...(i['complaints'] as string[]), ...(i['injuries'] as string[])])
    await page.getByRole('button', { name: LABELS.get(item)!, exact: true }).click();
  await page
    .getByRole('radiogroup', { name: 'Suspected cervical spine injury' })
    .getByRole('radio', { name: 'No', exact: true })
    .click();
}

function answerWith(api: FakeApi, id: string, body: Record<string, unknown>): void {
  api.answers.set(`POST /training/practice/${id}`, () => ({
    status: 200,
    body: { firedRules: [], differences: [], ...body },
  }));
}

async function save(page: Page): Promise<void> {
  await page.getByRole('button', { name: /^Confirm/ }).click();
  await expect(page.getByRole('dialog')).toContainText('this is not a real patient');
  await page.getByRole('button', { name: /^Yes, check my answer/ }).click();
}

test.describe('S17 training mode', () => {
  test('a practice triage is scored and never enters the device queue or the patient endpoints', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const api = await training(page, 'Nurse');
    await expect(page.getByRole('note')).toContainText('These patients are made up');
    await shot(page, 'start');
    await page.getByRole('button', { name: /P2/ }).first().click();
    await expect(page.getByRole('complementary', { name: 'The practice patient' })).toContainText(
      'Chest pain for one hour',
    );
    await expect(page.getByText('Not a real patient')).toBeVisible();
    await fill(page, 'chest-pain');
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await shot(page, 'form');
    answerWith(api, 'chest-pain', {
      passed: true,
      chosenZone: 'red',
      expectedZone: 'red',
      firedRules: ['chest_pain'],
    });
    await save(page);

    await expect(page.getByRole('heading', { name: 'Correct' })).toBeFocused();
    await expect(page.getByText('Because of: Chest Pain.')).toBeVisible();
    await expect(page.getByText('1 of 6 passed')).toBeVisible();
    await shot(page, 'correct');
    const [sent] = api.sent('POST', '/training/practice/chest-pain');
    const inputs = (sent.body as { inputs: Record<string, unknown> }).inputs;
    expect(inputs).toMatchObject({
      heartRate: 96,
      complaints: ['chest_pain'],
      pregnancy: 'not_applicable',
    });
    expect(await outbox(page)).toEqual([]);
    expect(
      api.received.filter((r) => r.method === 'POST' && r.path.startsWith('/arrivals')),
    ).toEqual([]);
    expect(sent.headers['x-user-activity']).toBe('1');
    expect(logs.join('\n')).not.toMatch(/chest_pain|TypeError|NG0/);
  });

  for (const c of CASES)
    test(`${c.token} filled in as described sends exactly the answer the server holds`, async ({
      page,
    }) => {
      const api = await training(page, 'Nurse');
      await page
        .getByRole('button', { name: new RegExp(c.token) })
        .first()
        .click();
      await fill(page, c.id);
      answerWith(api, c.id, { passed: true, chosenZone: 'red', expectedZone: 'red' });
      await save(page);
      await expect(page.getByRole('heading', { name: 'Correct' })).toBeVisible();
      const [sent] = api.sent('POST', `/training/practice/${c.id}`);
      const { temperatureC, ...inputs } = (sent.body as { inputs: Record<string, unknown> }).inputs;
      const { temperatureC: expected, ...rest } = c.inputs;
      expect(inputs).toMatchObject(rest);
      expect(temperatureC).toBeCloseTo(expected as number, 1);
    });

  test('a wrong reading is named, and the same patient can be tried again from an empty form', async ({
    page,
  }) => {
    const api = await training(page, 'Doctor', ['chest-pain']);
    await page.getByRole('button', { name: /P1/ }).first().click();
    await fill(page, 'fever-adult', { 'Pulse (/min)': '48' });
    answerWith(api, 'fever-adult', {
      passed: false,
      chosenZone: 'red',
      expectedZone: 'green',
      differences: [{ field: 'heartRate', given: '84', entered: '48' }],
    });
    await save(page);

    await expect(page.getByRole('heading', { name: 'Not yet' })).toBeVisible();
    await expect(page.getByText('The zone is different.')).toBeVisible();
    await expect(page.getByText('Pulse: the patient has 84, you entered 48')).toBeVisible();
    await shot(page, 'not-yet');
    const axe = await new AxeBuilder({ page })
      .include('th-training-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze();
    expect(axe.violations.map((v) => v.id)).toEqual([]);
    await page.getByRole('button', { name: 'Try P1 again' }).click();
    await expect(page.getByLabel('Pulse (/min)', { exact: true })).toHaveValue('');
  });

  test('without the network the answer is not kept, and the form says so', async ({ page }) => {
    const api = await training(page, 'Nurse');
    await page.getByRole('button', { name: /P2/ }).first().click();
    await fill(page, 'chest-pain');
    api.answers.set('POST /training/practice/chest-pain', () => ({ status: 0 }));
    await save(page);
    // On the confirm step itself: the form behind it is dimmed.
    await expect(page.getByRole('dialog').getByRole('alert')).toContainText(
      'Practice needs the network: try again.',
    );
    await shot(page, 'confirm');
    expect(await outbox(page)).toEqual([]);
  });

  test('a half-filled form is not lost by a tap on another patient, and a portrait tablet has a way back', async ({
    page,
  }) => {
    await training(page, 'Nurse');
    const pulse = page.getByLabel('Pulse (/min)', { exact: true });
    await page.setViewportSize({ width: 1280, height: 800 });
    await page.getByRole('button', { name: /P1/ }).first().click();
    await pulse.fill('84');
    await page.getByRole('button', { name: /^P2/ }).click();
    await expect(page.getByText('Readings for token P1 are not saved.')).toBeVisible();
    await page.getByRole('button', { name: 'Stay' }).click();
    await expect(pulse).toHaveValue('84');

    await page.setViewportSize({ width: 800, height: 1280 });
    await page.getByRole('button', { name: 'Back to list' }).click();
    await page.getByRole('button', { name: 'Leave without saving' }).click();
    await expect(page.getByRole('button', { name: /^P1/ })).toBeFocused();
  });

  test('a tap on the patient that is already open asks nothing and keeps the readings', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 1280, height: 800 });
    await training(page, 'Nurse');
    const first = page.getByRole('button', { name: /P1/ }).first();
    await first.click();
    const pulse = page.getByLabel('Pulse (/min)', { exact: true });
    await pulse.fill('84');
    await first.click();
    await expect(page.getByRole('button', { name: 'Leave without saving' })).toHaveCount(0);
    await expect(pulse).toHaveValue('84');
  });

  test('fits a phone without sideways scrolling', async ({ page }) => {
    await training(page, 'Nurse', ['chest-pain']);
    await page.setViewportSize({ width: 390, height: 844 });
    await shot(page, 'phone-list');
    // The whole start button shows; the list below begins after it.
    const start = await page.getByRole('button', { name: /^Start with P1/ }).boundingBox();
    const list = await page.getByRole('heading', { name: 'Practice patients' }).boundingBox();
    expect(start!.y + start!.height).toBeLessThan(list!.y);
    const wide = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(wide).toBeLessThanOrEqual(0);
    await page.getByRole('button', { name: /P1/ }).first().click();
    await expect(page.getByRole('complementary', { name: 'The practice patient' })).toBeVisible();
    await shot(page, 'phone-form');
    expect(
      await page.evaluate(
        () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
      ),
    ).toBeLessThanOrEqual(0);
  });

  test('the registration desk checks its connection and sees no practice patients', async ({
    page,
  }) => {
    const api = await training(page, 'DEO');
    await expect(page.getByRole('heading', { name: 'Practice patients' })).toHaveCount(0);
    await expect(page.getByRole('note')).toHaveCount(0);
    api.answers.set('POST /training/network-check', () => ({
      status: 200,
      body: { at: new Date().toISOString(), sent: 20, failed: 0, p95Ms: 42, passed: true },
    }));
    await page.getByRole('button', { name: 'Check the connection' }).click();
    await expect(page.getByText('Fast enough for TriageHub.')).toBeVisible({ timeout: 15_000 });
    await expect(page.getByText('No request lost, 95% answered within 42 ms.')).toBeVisible({
      timeout: 15_000,
    });
    const [sent] = api.sent('POST', '/training/network-check');
    expect(sent.body).toMatchObject({ sent: 20, failed: 0 });
    expect(sent.headers['x-user-activity']).toBe('1');
    await shot(page, 'desk');
  });
});
