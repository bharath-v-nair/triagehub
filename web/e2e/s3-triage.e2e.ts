import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { type FakeApi, collectConsole, fakeApiFor, outbox, signIn } from './fake-api';

const triages = async (page: Page) => (await outbox(page)).filter((e) => e.kind === 'RecordTriage');

const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/${name}-${test.info().project.name}.png` })
    : Promise.resolve();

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
    await expect(page.getByTestId('decision')).toContainText('SpO₂ 88 · SpO₂ <95%');
    // The reading that fired carries its own flag.
    await expect(page.locator('label.vital', { has: page.getByLabel('SpO2 (%)') })).toContainText(
      'Red',
    );
    await expect(
      page.locator('label.vital', { has: page.getByLabel('Pulse (/min)') }),
    ).not.toContainText('Red');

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
    // Who is triaging and which rules suggested the zone, before anything is saved (ADR 0022).
    await expect(dialog).toContainText('Triaged by Nurse Test Nurse');
    await expect(dialog).toContainText(`matches rules v${api.ruleVersion['versionNo']}`);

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
      overrideReasonCode: null,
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

  test('on an incomplete suggestion, Green is lowering and needs a reason (ADR 0023)', async ({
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
      .getByRole('radio', { name: 'Green', exact: true })
      .click();
    await page.getByRole('button', { name: 'Save Green with reason' }).click();
    await expect(
      page
        .getByRole('alert')
        .filter({ hasText: 'Not saved' })
        .getByRole('button', { name: 'Choose why the zone is lower' }),
    ).toBeVisible();
    await expect(page.getByRole('radio', { name: 'Re-measured: now normal' })).toBeFocused();
    await expect(page.getByRole('dialog')).toHaveCount(0);

    await page.getByRole('radio', { name: 'Wrong reading' }).click();
    await page.getByRole('button', { name: 'Save Green with reason' }).click();
    await expect(page.getByRole('dialog')).toContainText('Green');
    await yes(page).click();

    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({
      suggestedZone: 'incomplete',
      confirmedZone: 'green',
      overrideReasonCode: 'wrong_reading',
      overrideNote: null,
    });
  });

  test('on an incomplete suggestion, Yellow is one tap with no reason', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '067');
    await identity(page, '30', 'Male');
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await page
      .getByRole('radiogroup', { name: 'Or choose the zone' })
      .getByRole('radio', { name: 'Yellow', exact: true })
      .click();
    await expect(page.getByRole('radiogroup', { name: /Why lower/ })).toHaveCount(0);
    await page.getByRole('button', { name: 'Save Yellow', exact: true }).click();
    await yes(page).click();

    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({ confirmedZone: 'yellow', overrideReasonCode: null });
  });

  test('a nurse cannot lower Red: Yellow and Green are locked and say why', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '064');
    await identity(page, '60', 'Male');
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await expect(page.getByTestId('suggestion')).toContainText('Red');

    await page.getByRole('button', { name: 'Choose another zone' }).click();
    const zones = page.getByRole('radiogroup', { name: 'Choose the zone' });
    await expect(zones.getByRole('radio', { name: 'Yellow', exact: true })).toBeDisabled();
    await expect(zones.getByRole('radio', { name: 'Green', exact: true })).toBeDisabled();
    await expect(
      page.getByText('Only a doctor can lower Red. Save Red, then ask the doctor.'),
    ).toBeVisible();
    await shot(page, 's3-red-locked');
    // Still reachable by keyboard, so a screen reader hears why.
    await expect(
      zones.getByRole('radio', { name: 'Green', exact: true }),
    ).toHaveAccessibleDescription('Only a doctor can lower Red. Save Red, then ask the doctor.');
    await zones.getByRole('radio', { name: 'Green', exact: true }).click({ force: true });
    await expect(zones.getByRole('radio', { name: 'Green', exact: true })).toHaveAttribute(
      'aria-checked',
      'false',
    );
  });

  test("a nurse's lower zone is dropped when the suggestion then turns Red", async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '069');
    await identity(page, '60', 'Male');
    await vitals(page, { 'Temperature (°F)': '98.6' });
    await page
      .getByRole('radiogroup', { name: 'Or choose the zone' })
      .getByRole('radio', { name: 'Green', exact: true })
      .click();
    await expect(page.getByRole('button', { name: 'Save Green with reason' })).toBeVisible();

    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await expect(page.getByRole('button', { name: 'Save Green with reason' })).toHaveCount(0);
    await expect(
      page.getByRole('radio', { name: 'Green', exact: true, checked: true }),
    ).toHaveCount(0);
  });

  test('a doctor may lower Red with a reason, and the form says it moves down', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Doctor');
    await signIn(page);
    // A doctor's home is the board (ADR 0022); triage is one tap away.
    await page.getByRole('link', { name: 'Triage' }).click();
    await openToken(page, '068');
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
    await page.getByRole('radio', { name: 'Normal for this patient' }).click();
    await page.getByLabel('Note').fill('Noisy breathing is her usual');
    await page.getByRole('button', { name: 'Save Yellow with reason' }).click();
    await expect(page.getByRole('dialog')).toContainText('Yellow');
    await yes(page).click();

    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({
      suggestedZone: 'red',
      confirmedZone: 'yellow',
      overrideReasonCode: 'normal_for_patient',
      overrideNote: 'Noisy breathing is her usual',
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

  test('a half-filled form is never wiped by opening another patient', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.board = [deskItem('061'), deskItem('062')];
    await signIn(page);
    await page.setViewportSize({ width: 1280, height: 800 });
    const row = (token: string) => page.getByTestId('retriage-row').filter({ hasText: token });
    const pulse = page.getByLabel('Pulse (/min)', { exact: true });
    const question = page.getByText('Readings for token 061 are not saved.');
    const stay = page.getByRole('button', { name: 'Stay' });

    // Nothing typed, nothing to lose: the next patient opens at once.
    await row('062').click();
    await row('061').click();
    await expect(page.locator('#tf-title')).toContainText('061');
    await pulse.fill('84');

    await row('062').click();
    await expect(question).toBeVisible();
    await expect(stay).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(question).toBeHidden();
    await expect(page.locator('#tf-title')).toBeFocused();
    await expect(pulse).toHaveValue('84');

    // By token too, and the token stays in its field.
    await openToken(page, '062');
    await expect(question).toBeVisible();
    await expect(page.getByLabel('Slip token')).toHaveValue('062');
    await stay.click();

    // The patient who is open already: nothing changes, nothing is asked.
    await row('061').click();
    await expect(question).toBeHidden();
    await expect(pulse).toHaveValue('84');

    await row('062').click();
    await page.getByRole('button', { name: 'Leave without saving' }).click();
    await expect(row('061')).toBeFocused();
    await row('062').click();
    await expect(page.locator('#tf-title')).toContainText('062');
    await expect(pulse).toHaveValue('');
  });

  test('a chosen zone alone counts as entered, and an open confirm step is never asked over', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.board = [deskItem('061'), deskItem('062')];
    await signIn(page);
    await page.setViewportSize({ width: 1280, height: 800 });
    const row = (token: string) => page.getByTestId('retriage-row').filter({ hasText: token });
    const question = page.getByText('Readings for token 061 are not saved.');
    const red = page
      .getByRole('radiogroup', { name: 'Or choose the zone' })
      .getByRole('radio', { name: 'Red', exact: true });

    await row('061').click();
    await red.click();
    await row('062').click();
    await expect(question).toBeVisible();
    await page.getByRole('button', { name: 'Stay' }).click();
    await expect(red).toBeChecked();

    await vitals(page, { 'Temperature (°F)': '98.6' });
    await page.getByRole('button', { name: /^(Confirm|Save) Red/ }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await row('062').focus();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('dialog')).toBeVisible();
    await expect(question).toHaveCount(0);
    await expect(page.locator('#tf-title')).toContainText('061');
  });

  test('leaving through the menu or browser back asks before a half-filled form is lost', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.board = [deskItem('061')];
    await signIn(page);
    await page.setViewportSize({ width: 1280, height: 800 });
    const asked: string[] = [];
    let leave = false;
    page.on('dialog', (d) => {
      asked.push(d.message());
      void (leave ? d.accept() : d.dismiss());
    });
    const menu = (name: string) =>
      page.getByRole('navigation', { name: 'Screens' }).getByRole('link', { name });
    const row = page.getByTestId('retriage-row').filter({ hasText: '061' });
    const pulse = page.getByLabel('Pulse (/min)', { exact: true });

    // An open form with nothing entered asks nothing.
    await menu('Board').click();
    await expect(page).toHaveURL(/\/board$/);
    await menu('Triage').click();
    await row.click();
    await menu('Board').click();
    await expect(page).toHaveURL(/\/board$/);
    expect(asked).toEqual([]);

    await menu('Triage').click();
    await row.click();
    await pulse.fill('84');
    await menu('Board').click();
    await expect.poll(() => asked.length).toBe(1);
    expect(asked[0]).toContain('This triage is not saved');
    await expect(page).toHaveURL(/\/triage$/);
    await expect(pulse).toHaveValue('84');

    await page.evaluate(() => history.back());
    await expect.poll(() => asked.length).toBe(2);
    await expect(page).toHaveURL(/\/triage$/);
    await expect(pulse).toHaveValue('84');

    leave = true;
    await menu('Board').click();
    await expect(page).toHaveURL(/\/board$/);
    expect(asked).toHaveLength(3);

    // A lock never waits for an answer.
    await menu('Triage').click();
    await row.click();
    await pulse.fill('84');
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    expect(asked).toHaveLength(3);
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

test.describe('S3 rule version 2: "No pulse" and the cervical-spine answer (step R1)', () => {
  async function adultOnTablet(page: Page) {
    await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '071');
    await identity(page, '45', 'Male');
    await page.getByRole('radio', { name: 'Patent airway' }).click();
    await vitals(page, {
      'Resp. rate (/min)': '16',
      'SpO2 (%)': '98',
      'Systolic BP (mmHg)': '120',
      'Diastolic BP (mmHg)': '80',
    });
  }

  test('"No pulse felt" with unresponsive suggests Red and shows the doctor-now marker; the pulse takes no value', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '072');
    await identity(page, '60', 'Male');
    await vitals(page, { 'Pulse (/min)': '40' });

    await page.getByRole('checkbox', { name: 'No pulse felt' }).click();
    await expect(page.getByLabel('Pulse (/min)', { exact: true })).toBeDisabled();
    await expect(page.getByLabel('Pulse (/min)', { exact: true })).toHaveValue('');
    await page.getByRole('radio', { name: 'Unresponsive', exact: true }).click();

    await expect(page.getByTestId('suggestion')).toContainText('Red');
    const marker = page.getByTestId('decision').locator('.dead-marker');
    await expect(marker).toHaveText('No pulse on arrival · doctor now');
    await expect(page.getByTestId('decision')).toContainText('Tell the doctor in person now.');
    await expect(
      page.locator('label.vital', { has: page.getByLabel('Pulse (/min)') }),
    ).toContainText('Red');

    // Unstable Red: "could not measure" temperature is allowed (ADR 0017).
    // A toggle the size of every other choice (no browser check box), so tap it and read its state.
    const notMeasured = page.getByRole('checkbox', { name: /could not measure/i });
    await notMeasured.click();
    await expect(notMeasured).toHaveAttribute('aria-checked', 'true');
    await confirmButton(page).click();
    await yes(page).click();
    const sent = await sentOnce(page, api);
    expect(sent.body).toMatchObject({
      suggestedZone: 'red',
      confirmedZone: 'red',
      inputs: { noPulse: true, heartRate: null, avpu: 'unresponsive' },
    });
  });

  test('a blank pulse with unresponsive is Red but never the no-pulse marker (H24)', async ({
    page,
  }) => {
    await adultOnTablet(page);
    await page.getByRole('radio', { name: 'Unresponsive', exact: true }).click();

    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await expect(page.getByTestId('decision').locator('.dead-marker')).toHaveCount(0);
    await expect(page.getByRole('checkbox', { name: 'No pulse felt' })).toHaveAttribute(
      'aria-checked',
      'false',
    );
  });

  test('no Green until the cervical spine is answered; "not assessed" stays incomplete; suspected asks the breath count', async ({
    page,
  }) => {
    await adultOnTablet(page);
    await vitals(page, { 'Pulse (/min)': '80' });
    await page.getByRole('radio', { name: 'Alert', exact: true }).click();
    await page.getByRole('button', { name: 'Fever', exact: true }).click();

    const suggestion = page.getByTestId('suggestion');
    await expect(suggestion).toContainText('Incomplete');
    await expect(page.getByTestId('decision')).toContainText('Missing: cervical spine');
    await page.getByRole('button', { name: 'Enter cervical spine' }).click();
    await expect(page.getByRole('radio', { name: 'No', exact: true })).toBeFocused();

    const group = page.getByRole('radiogroup', { name: 'Suspected cervical spine injury' });
    await group.getByRole('radio', { name: 'Not assessed' }).click();
    await expect(suggestion).toContainText('Incomplete');
    await expect(page.getByText('Not assessed counts as unknown')).toBeVisible();
    // An answer, not a gap: the bar says so and does not send the nurse back to it.
    await expect(page.getByTestId('decision')).toContainText('Cervical spine not assessed');
    await expect(page.getByTestId('decision')).not.toContainText('Missing: cervical spine');
    await expect(page.getByRole('button', { name: 'Enter cervical spine' })).toHaveCount(0);

    await group.getByRole('radio', { name: 'No', exact: true }).click();
    await expect(suggestion).toContainText('Green');
    await expect(page.getByLabel('Single breath count', { exact: true })).toHaveCount(0);

    await group.getByRole('radio', { name: 'Yes, suspected' }).click();
    await expect(suggestion).toContainText('Incomplete');
    await vitals(page, { 'Single breath count': '12' });
    await expect(suggestion).toContainText('Red');
    await expect(page.getByTestId('decision')).toContainText(
      'Breath count 12 · Cervical spine injury with SBC <15',
    );
  });
});
