import { randomUUID } from 'node:crypto';
import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, outbox, sessionFor, signIn } from './fake-api';
import { setDark } from './theme';

/** Voice entry on S3 (ADR 0048): no value reaches the form without a tap, and the form never needs the panel. */
const CALL = randomUUID();
const val = (sign: string, value: string, more: object = {}) => ({
  sign,
  value,
  unit: null,
  heard: `${sign} ${value}`,
  note: null,
  soundsLike: null,
  ...more,
});
const READ = {
  callId: CALL,
  outcome: 'read',
  readBy: 'model',
  values: [
    val('heartRate', '98', { heard: 'pulse ninety eight' }),
    val('spo2', '88', { heard: 'saturation 88' }),
    val('systolicBp', '150', { heard: 'BP 150 over 90', note: 'sounds_alike', soundsLike: '115' }),
    val('temperature', '100.8', { unit: 'F', heard: 'temperature 100.8', note: 'unit_not_said' }),
  ],
  refused: [{ sign: 'painScore', problem: 'sign_not_named' }],
};

/** A browser with speech recognition: the test says the words. */
function fakeSpeech() {
  class Fake {
    lang = '';
    onresult: ((e: unknown) => void) | null = null;
    onerror: ((e: unknown) => void) | null = null;
    onend: (() => void) | null = null;
    start() {
      (window as unknown as Record<string, unknown>)['mic'] = this;
    }
    say(text: string) {
      this.onresult?.({ results: [{ isFinal: true, 0: { transcript: text } }] });
    }
    stop() {
      this.onend?.();
    }
    abort() {
      (window as unknown as Record<string, unknown>)['aborted'] = true;
      this.onend?.();
    }
  }
  (window as unknown as Record<string, unknown>)['SpeechRecognition'] = Fake;
}

function item(token: string) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 52,
    sex: 'male',
    mainComplaint: null,
    zone: null,
    arrivedAt: new Date(Date.now() - 5 * 60_000).toISOString(),
    waitingMinutes: 5,
    timerState: 'on_time',
    stage: 'registered',
    status: 'waiting',
    nextRetriageDueAt: null,
    version: 1,
  };
}

async function start(
  page: Page,
  options: { microphone?: boolean; on?: boolean; reply?: object } = {},
) {
  await page.addInitScript(fakeSpeech);
  const api = new FakeApi({ ...sessionFor('Nurse', 'Sr Test'), deviceKind: 'tablet' });
  api.board = [item('061'), item('062')];
  api.answers.set('GET /ai/features', () => ({
    status: 200,
    body: {
      features: [{ feature: 'voice-vitals', enabled: options.on ?? true }],
      voice: { microphone: options.microphone ?? true, examples: [] },
    },
  }));
  api.answers.set('POST /ai/voice/read', () => ({ status: 200, body: options.reply ?? READ }));
  api.answers.set(`POST /ai/calls/${CALL}/reviews`, () => ({ status: 204 }));
  await api.attach(page);
  await signIn(page);
  await page.getByTestId('retriage-row').filter({ hasText: '061' }).click();
  await page.getByRole('button', { name: 'Say or paste the readings' }).click();
  return api;
}

const panel = (page: Page) => page.getByRole('region', { name: 'Say or paste the readings' });
const pulse = (page: Page) => page.getByLabel('Pulse (/min)', { exact: true });
const spo2 = (page: Page) => page.getByLabel('SpO2 (%)', { exact: true });
const say = (page: Page, text: string) =>
  page.evaluate((t) => (window as unknown as { mic: { say(x: string): void } }).mic.say(t), text);

/** Taps closer than 400 ms to the last change are taken as slips. */
const settle = (page: Page) => page.waitForTimeout(450);

async function paste(page: Page) {
  await panel(page)
    .getByLabel('What you said, or type here')
    .fill('pulse ninety eight, saturation 88');
  await panel(page).getByRole('button', { name: 'Find the readings' }).click();
  await expect(panel(page).getByText('Check each value.')).toBeVisible();
  await settle(page);
}

test('tap, speak, tap: the values wait for the nurse, one by one', async ({ page }) => {
  const api = await start(page);
  await panel(page).getByRole('radio', { name: 'മലയാളം' }).click();
  await panel(page).getByRole('button', { name: 'Tap and speak' }).click();
  await say(page, 'pulse ninety eight');
  await expect(panel(page).getByLabel('What you said, or type here')).toHaveValue(
    'pulse ninety eight',
  );
  expect(api.sent('POST', '/ai/voice/read')).toHaveLength(0);
  await panel(page).getByRole('button', { name: 'Listening. Tap to stop' }).click();

  await expect(panel(page).getByRole('listitem').first()).toContainText('SpO₂');
  await expect(panel(page)).toContainText('150 or 115?');
  await expect(panel(page)).toContainText('Pain score: no number was said clearly');
  await expect(pulse(page)).toHaveValue('');

  await settle(page);
  await panel(page).getByRole('button', { name: 'Use 98 /min for Pulse' }).click();
  await expect(pulse(page)).toHaveValue('98');
  await expect(spo2(page)).toHaveValue('');
  // The second tap of a double tap does not take the next value.
  await settle(page);
  await panel(page).getByRole('button', { name: 'Undo for Pulse' }).click();
  await expect(pulse(page)).toHaveValue('');
  await settle(page);
  await panel(page).getByRole('button', { name: 'Use 88 % for SpO₂' }).click();
  await panel(page).getByRole('button', { name: 'Use 98 /min for Pulse' }).dispatchEvent('click');
  await expect(spo2(page)).toHaveValue('88');
  await expect(pulse(page)).toHaveValue('');
  for (const name of ['Pulse', 'Systolic BP', 'Temperature']) {
    await settle(page);
    await panel(page)
      .getByRole('button', { name: `Do not use for ${name}` })
      .click();
  }
  await spo2(page).fill('89');
  await expect(panel(page)).toContainText('Now 89 in the form');
  expect(api.sent('POST', `/ai/calls/${CALL}/reviews`)).toHaveLength(0);
  await panel(page).getByRole('button', { name: 'Close voice entry' }).click();
  await expect
    .poll(() => api.sent('POST', `/ai/calls/${CALL}/reviews`).map((r) => r.body))
    .toEqual([
      {
        fields: [
          { field: 'spo2', decision: 'edited' },
          { field: 'heartRate', decision: 'rejected' },
          { field: 'systolicBp', decision: 'rejected' },
          { field: 'temperature', decision: 'rejected' },
        ],
      },
    ]);
});

test('a value in the form is never replaced without its number on the button', async ({ page }) => {
  await start(page);
  await spo2(page).fill('92');
  await pulse(page).fill('62');
  await paste(page);
  await panel(page).getByRole('button', { name: 'Keep 92 for SpO₂' }).click();
  await expect(spo2(page)).toHaveValue('92');
  await settle(page);
  await panel(page).getByRole('button', { name: 'Replace 62 with 98 /min' }).click();
  await expect(pulse(page)).toHaveValue('98');
});

test('a value that waits stops the save and the change of patient', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await start(page);
  await paste(page);
  await page
    .getByRole('form', { name: /triage · token 061/i })
    .evaluate((f) => (f as HTMLFormElement).requestSubmit());
  await expect(page.locator('#ve-remind')).toBeFocused();
  await expect(page.locator('#ve-remind')).toContainText('4 left');
  // Both panes are on screen here: the next patient is one tap away.
  await page.getByTestId('retriage-row').filter({ hasText: '062' }).click();
  await expect(page.getByText('Readings for token 061 are not saved.')).toBeVisible();
  expect(await outbox(page)).toHaveLength(0);
});

test('with the rules as the only reader the panel says nothing about AI', async ({ page }) => {
  await start(page, {
    reply: { ...READ, readBy: 'rules', callId: '00000000-0000-0000-0000-000000000000' },
  });
  await paste(page);
  await expect(panel(page)).toContainText('Check each value.');
  await expect(panel(page)).not.toContainText('AI');
});

test('when the model does not answer the panel says that fixed rules read the words, and reviews nothing', async ({
  page,
}) => {
  const api = await start(page, {
    reply: { ...READ, readBy: 'rules_fallback', callId: '00000000-0000-0000-0000-000000000000' },
  });
  await paste(page);
  await expect(panel(page)).toContainText('The AI did not answer.');
  await panel(page).getByRole('button', { name: 'Use 88 % for SpO₂' }).click();
  for (const name of ['Pulse', 'Systolic BP', 'Temperature']) {
    await settle(page);
    await panel(page)
      .getByRole('button', { name: `Do not use for ${name}` })
      .click();
  }
  await panel(page).getByRole('button', { name: 'Close voice entry' }).click();
  await expect(panel(page)).toHaveCount(0);
  await expect(spo2(page)).toHaveValue('88');
  expect(api.received.filter((r) => r.path.endsWith('/reviews'))).toHaveLength(0);
});

test('switched off, no connection, or no microphone: one sentence, and typing works', async ({
  page,
}) => {
  const api = await start(page, { on: false });
  await expect(panel(page)).toContainText('switched off');
  await expect(panel(page).getByRole('button', { name: 'Tap and speak' })).toHaveCount(0);
  api.answers.set('GET /ai/features', () => ({ status: 0 }));
  await panel(page).getByRole('button', { name: 'Try again' }).click();
  await expect(panel(page)).toContainText('No connection');
  await pulse(page).fill('84');
  await expect(pulse(page)).toHaveValue('84');
});

test('words that could not be read are asked about, and dropping them lets the nurse go on', async ({
  page,
}) => {
  const api = await start(page);
  api.answers.set('POST /ai/voice/read', () => ({ status: 0 }));
  await panel(page).getByRole('button', { name: 'Tap and speak' }).click();
  await say(page, 'saturation 88');
  await panel(page).getByRole('button', { name: 'Listening. Tap to stop' }).click();
  await expect(panel(page)).toContainText('No connection');
  await panel(page).getByRole('button', { name: 'Close voice entry' }).click();
  await expect(page.locator('#ve-remind')).toContainText('saturation 88');
  await panel(page).getByRole('button', { name: 'Drop the words' }).click();
  await panel(page).getByRole('button', { name: 'Close voice entry' }).click();
  await expect(panel(page)).toHaveCount(0);
});

test('a late failure of the feature list does not hide values that wait', async ({ page }) => {
  await start(page);
  await panel(page).getByRole('button', { name: 'Close voice entry' }).click();
  let fail: () => void = () => undefined;
  await page.route('**/ai/features', async (route) => {
    await new Promise<void>((done) => (fail = done));
    await route.abort();
  });
  await page.getByRole('button', { name: 'Say or paste the readings' }).click();
  await paste(page);
  const failed = page.waitForEvent('requestfailed');
  fail();
  await failed;
  await expect(panel(page).getByRole('button', { name: 'Use 88 % for SpO₂' })).toBeVisible();
});

test('a change of patient stops the microphone and carries nothing over', async ({ page }) => {
  await page.setViewportSize({ width: 1280, height: 800 });
  await start(page);
  await panel(page).getByRole('button', { name: 'Tap and speak' }).click();
  await say(page, 'saturation 88');
  await page.getByTestId('retriage-row').filter({ hasText: '062' }).click();
  await page.getByRole('button', { name: 'Leave without saving' }).click();
  await page.getByTestId('retriage-row').filter({ hasText: '062' }).click();
  expect(await page.evaluate(() => (window as unknown as { aborted?: boolean }).aborted)).toBe(
    true,
  );
  await page.getByRole('button', { name: 'Say or paste the readings' }).click();
  await expect(panel(page).getByLabel('What you said, or type here')).toHaveValue('');
});

test('the microphone stays away where the hospital has not allowed it', async ({ page }) => {
  const answered = page.waitForResponse('**/ai/features');
  await start(page, { microphone: false });
  await answered;
  await expect(panel(page).getByLabel('What you said, or type here')).toBeVisible();
  await expect(panel(page).getByRole('button', { name: 'Tap and speak' })).toHaveCount(0);
});

for (const [name, width, height] of [
  ['tablet', 800, 1280],
  ['landscape', 1280, 800],
  ['phone', 390, 844],
] as const)
  test(`fits and reads well on ${name}, light and dark`, async ({ page }) => {
    await page.setViewportSize({ width, height });
    await start(page);
    await page.getByLabel('Systolic BP (mmHg)', { exact: true }).fill('120');
    await paste(page);
    await panel(page).getByRole('button', { name: 'Use 98 /min for Pulse' }).click();
    const wide = await panel(page).evaluate((e) => e.scrollWidth > e.clientWidth + 1);
    expect(wide).toBe(false);
    for (const dark of [false, true]) {
      await setDark(page, dark);
      const found = await new AxeBuilder({ page }).include('th-voice-entry').analyze();
      expect(found.violations.map((v) => v.id)).toEqual([]);
      if (process.env['VOICE_SHOTS'])
        await panel(page).screenshot({
          path: `${process.env['VOICE_SHOTS']}/${name}-${dark ? 'dark' : 'light'}.png`,
        });
    }
  });
