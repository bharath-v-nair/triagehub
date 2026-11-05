import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { type FakeApi, collectConsole, fakeApiFor, outbox, signIn } from './fake-api';

const triages = async (page: Page) => (await outbox(page)).filter((e) => e.kind === 'RecordTriage');

const UUID_V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

async function openToken(page: Page, token: string): Promise<void> {
  await page.getByLabel('Slip token').fill(token);
  await page.getByRole('button', { name: 'Open', exact: true }).click();
}

async function identity(page: Page, age: string, sex: string): Promise<void> {
  await page.getByLabel('Age', { exact: true }).fill(age);
  await page.getByRole('radio', { name: sex, exact: true }).click();
}

async function vitals(page: Page, v: Record<string, string>): Promise<void> {
  for (const [label, value] of Object.entries(v))
    await page.getByLabel(label, { exact: true }).fill(value);
}

const confirmButton = (page: Page) => page.getByRole('button', { name: /^Confirm/ });
const yes = (page: Page) => page.getByRole('button', { name: /^Yes, save triage/ });

/** One triage queued and one sent, then the body that was sent. */
async function sentOnce(page: Page, api: FakeApi) {
  await expect.poll(async () => (await triages(page)).map((e) => e.status)).toEqual(['synced']);
  const sent = api.received.filter((r) => r.method === 'POST' && r.path.endsWith('/triages'));
  expect(sent).toHaveLength(1);
  return sent[0];
}

function deskItem(token: string, patch: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: null,
    zone: null,
    arrivedAt: new Date(Date.now() - 6 * 60_000).toISOString(),
    waitingMinutes: 6,
    timerState: 'on_time',
    stage: 'registered',
    status: 'waiting',
    nextRetriageDueAt: null,
    version: 1,
    ...patch,
  };
}

test.describe('S3 triage', () => {
  test('suggests from the rule version, flags the reading, and saves only after the patient is confirmed', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '058');
    await expect(page.getByText("Token 058 isn't on this tablet")).toBeVisible();
    await page.getByLabel('Name (as on the slip)').fill('Synthetic Ravi');
    await identity(page, '40', 'Male');
    await page.getByRole('radio', { name: 'Patent airway' }).click();
    await vitals(page, {
      'Resp. rate (/min)': '20',
      'SpO2 (%)': '88',
      'Pulse (/min)': '90',
      'Systolic BP (mmHg)': '120',
      'Diastolic BP (mmHg)': '80',
    });
    await page.getByRole('radio', { name: 'Alert', exact: true }).click();

    const suggestion = page.getByTestId('suggestion');
    await expect(suggestion).toContainText('Red');
    await expect(page.getByTestId('decision')).toContainText('SpO2 <95% · 88');
    // The reading that fired carries its own flag.
    await expect(page.locator('label.vital', { has: page.getByLabel('SpO2 (%)') })).toContainText(
      'Red · SpO2 <95%',
    );
    await expect(
      page.locator('label.vital', { has: page.getByLabel('Pulse (/min)') }),
    ).not.toContainText('Red ·');

    // Temperature (°F, the site default) is required before anything is saved: the error names it and focuses it (B4).
    await confirmButton(page).click();
    await expect(
      page
        .getByRole('alert')
        .filter({ hasText: 'Not saved' })
        .getByRole('button', { name: 'Enter the temperature' }),
    ).toBeVisible();
    await expect(page.getByLabel('Temperature (°F)', { exact: true })).toBeFocused();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await vitals(page, { 'Temperature (°F)': '99.3' });

    await confirmButton(page).click();
    const dialog = page.getByRole('dialog', { name: 'Confirm patient before saving' });
    await expect(dialog).toContainText('058');
    await expect(dialog).toContainText('Synthetic Ravi');
    await expect(dialog).toContainText('40 years');
    await expect(dialog).toContainText('Male');
    await expect(dialog).toContainText('Red');

    // "No" goes back to the form without saving.
    await dialog.getByRole('button', { name: 'No, wrong patient' }).click();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await expect(page.getByLabel('SpO2 (%)', { exact: true })).toHaveValue('88');
    // Nothing was queued on the device, so nothing can be sent later either.
    expect(await triages(page)).toEqual([]);

    await confirmButton(page).click();
    await yes(page).click();
    await expect(
      page.getByRole('status').filter({ hasText: 'Triage saved for token 058' }),
    ).toBeVisible();

    const sent = await sentOnce(page, api);
    expect(sent.path).toMatch(/^\/arrivals\/[0-9a-f-]{36}\/triages$/);
    expect(sent.headers['idempotency-key']).toMatch(UUID_V7);
    expect(sent.headers['x-staff-id']).toBe(api.account.staffId);
    expect(sent.body).toMatchObject({
      ruleVersionId: api.ruleVersion['ruleVersionId'],
      suggestedZone: 'red',
      confirmedZone: 'red',
      overrideReason: null,
      stubToken: '058',
      inputs: {
        spo2: 88,
        ageMonths: 480,
        sex: 'male',
        airway: 'patent',
        // 99.3 °F to 2 decimals, so it comes back as entered (ADR 0019 §9).
        temperatureC: 37.39,
        temperatureUnit: 'F',
        pregnancy: 'not_applicable',
      },
    });
    expect(JSON.stringify(sent.body)).not.toContain('Synthetic Ravi');

    // The next triage starts empty, and 058 now waits for its re-triage in the list.
    await openToken(page, '059');
    await expect(page.getByLabel('SpO2 (%)', { exact: true })).toHaveValue('');
    await expect(page.getByTestId('retriage-row').filter({ hasText: '058' })).toBeVisible();
    expect(logs.join('\n')).not.toContain('Synthetic Ravi');
  });

  test('an incomplete suggestion needs the nurse to choose a zone and give a reason', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '061');
    await identity(page, '30', 'Male');
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await expect(page.getByTestId('suggestion')).toContainText('No suggestion yet');
    await expect(confirmButton(page)).toHaveCount(0);

    // "Enter airway" takes the nurse to the first missing reading.
    await page.getByRole('button', { name: 'Enter airway' }).click();
    await expect(page.getByRole('radio', { name: 'Patent airway' })).toBeFocused();

    await page
      .getByRole('radiogroup', { name: 'Or choose the zone' })
      .getByRole('radio', { name: 'Yellow', exact: true })
      .click();
    await page.getByRole('button', { name: 'Save Yellow with reason' }).click();
    await expect(
      page
        .getByRole('alert')
        .filter({ hasText: 'Not saved' })
        .getByRole('button', { name: 'Choose the reason for a different zone' }),
    ).toBeVisible();
    await expect(page.getByRole('radio', { name: 'Re-measured' })).toBeFocused();
    await expect(page.getByRole('dialog')).toHaveCount(0);

    await page.getByRole('radio', { name: 'Clinical judgement' }).click();
    await page.getByRole('button', { name: 'Save Yellow with reason' }).click();
    await expect(page.getByRole('dialog')).toContainText('Yellow');
    await yes(page).click();

    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({
      suggestedZone: 'incomplete',
      confirmedZone: 'yellow',
      overrideReason: 'Clinical judgement',
    });
  });

  test('another zone than the suggestion needs a reason, and says when it moves down', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '064');
    await identity(page, '60', 'Male');
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await expect(page.getByTestId('suggestion')).toContainText('Red');

    await page.getByRole('button', { name: 'Choose another zone' }).click();
    await page
      .getByRole('radiogroup', { name: 'Choose the zone' })
      .getByRole('radio', { name: 'Yellow', exact: true })
      .click();
    await expect(page.getByText('Moving down: under-triage')).toBeVisible();
    await page.getByRole('radio', { name: 'Known baseline' }).click();
    await page.getByLabel('Note').fill('Noisy breathing is her usual');
    await page.getByRole('button', { name: 'Save Yellow with reason' }).click();
    await expect(page.getByRole('dialog')).toContainText('Yellow');
    await yes(page).click();

    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({
      suggestedZone: 'red',
      confirmedZone: 'yellow',
      overrideReason: 'Known baseline: Noisy breathing is her usual',
    });
  });

  test('a temperature that fits the other unit is asked about, never converted', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '063');
    await identity(page, '30', 'Male');
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await expect(
      page.getByRole('radiogroup', { name: 'Temperature unit' }).getByRole('radio', { name: '°F' }),
    ).toHaveAttribute('aria-checked', 'true');
    await vitals(page, { 'Temperature (°F)': '37.4' });
    const slip = page.getByRole('alert').filter({ hasText: '37.4 °F? Did you mean °C?' });
    await expect(slip).toBeVisible();

    // Not saved while the question is open.
    await confirmButton(page).click();
    await expect(
      page
        .getByRole('alert')
        .filter({ hasText: 'Not saved' })
        .getByRole('button', { name: 'Answer the temperature question' }),
    ).toBeVisible();
    await expect(page.getByRole('dialog')).toHaveCount(0);

    await slip.getByRole('button', { name: 'Yes, 37.4 °C' }).click();
    await expect(page.getByLabel('Temperature (°C)', { exact: true })).toHaveValue('37.4');
    await expect(slip).toHaveCount(0);
    await confirmButton(page).click();
    await yes(page).click();
    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({ inputs: { temperatureC: 37.4, temperatureUnit: 'C' } });
  });

  test('a °C site pre-selects °C', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.account.temperatureUnit = 'C';
    await signIn(page);
    await openToken(page, '065');
    await expect(page.getByLabel('Temperature (°C)', { exact: true })).toBeVisible();
  });

  test("the desk's name, age and sex are shown, not asked again (B3)", async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    const adult = deskItem('070', {
      displayName: 'Synthetic Meera K',
      ageYears: 34,
      sex: 'female',
    });
    const infant = deskItem('071', {
      displayName: 'Synthetic baby of Anu',
      ageYears: 0,
      sex: 'male',
    });
    api.board = [adult, infant];
    await signIn(page);

    await page.getByTestId('retriage-row').filter({ hasText: '070' }).click();
    await expect(page.getByRole('heading', { name: /token 070/ })).toContainText(
      'Synthetic Meera K',
    );
    await expect(page.getByRole('heading', { name: /token 070/ })).toContainText('Female');
    await expect(page.getByRole('heading', { name: /token 070/ })).toContainText('34 y');
    await expect(page.getByLabel('Age', { exact: true })).toHaveCount(0);
    await expect(page.getByRole('radiogroup', { name: 'Sex' })).toHaveCount(0);
    // A woman of 34: the pregnancy question is asked.
    await expect(page.getByRole('radiogroup', { name: 'Pregnant' })).toBeVisible();

    // Under a year the desk records 0 years: the nurse enters the months.
    await page.getByTestId('retriage-row').filter({ hasText: '071' }).click();
    await expect(page.getByLabel('Age', { exact: true })).toHaveValue('');
    await expect(
      page.getByRole('radiogroup', { name: 'Age in' }).getByRole('radio', { name: 'Months' }),
    ).toHaveAttribute('aria-checked', 'true');
  });

  test('a double tap on "Yes" saves one triage', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '062');
    await identity(page, '50', 'Male');
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await confirmButton(page).click();
    await yes(page).dblclick();
    await expect(
      page.getByRole('status').filter({ hasText: 'Triage saved for token 062' }),
    ).toBeVisible();
    await sentOnce(page, api);
  });
});
