import { type Page, expect, test } from '@playwright/test';
import { collectConsole, fakeApiFor, outbox, signIn } from './fake-api';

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

test.describe('S3 triage', () => {
  test('suggests from the rule version, and saves only after the patient is confirmed', async ({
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
    await expect(suggestion).toContainText('SpO2 <95%');

    // Temperature is required before anything is saved.
    await page.getByRole('button', { name: 'Save triage' }).click();
    await expect(page.getByText('Enter the temperature')).toBeVisible();
    await expect(page.getByRole('dialog')).toHaveCount(0);
    await vitals(page, { 'Temperature (°C)': '37.2' });

    await page.getByRole('button', { name: 'Save triage' }).click();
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

    await page.getByRole('button', { name: 'Save triage' }).click();
    await page.getByRole('button', { name: 'Yes, this patient' }).click();
    await expect(
      page.getByRole('status').filter({ hasText: 'Triage saved for token 058' }),
    ).toBeVisible();

    // Once everything queued is sent: exactly one triage queued, exactly one sent.
    await expect.poll(async () => (await triages(page)).map((e) => e.status)).toEqual(['synced']);
    expect(
      api.received.filter((r) => r.method === 'POST' && r.path.endsWith('/triages')),
    ).toHaveLength(1);
    const sent = api.received.find((r) => r.method === 'POST' && r.path.endsWith('/triages'))!;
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
        temperatureC: 37.2,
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
    await vitals(page, { 'Temperature (°C)': '37' });
    await expect(page.getByTestId('suggestion')).toContainText('Incomplete');

    await page.getByRole('button', { name: 'Save triage' }).click();
    await expect(page.getByText('Choose the zone')).toBeVisible();
    await expect(page.getByText('Give the reason')).toBeVisible();
    await expect(page.getByRole('dialog')).toHaveCount(0);

    await page
      .getByRole('radiogroup', { name: 'Zone' })
      .getByRole('radio', { name: 'Yellow', exact: true })
      .click();
    await page.getByLabel('Reason').selectOption('Clinical judgement');
    await page.getByRole('button', { name: 'Save triage' }).click();
    await expect(page.getByRole('dialog')).toContainText('Yellow');
    await page.getByRole('button', { name: 'Yes, this patient' }).click();

    // Once everything queued is sent: exactly one triage queued, exactly one sent.
    await expect.poll(async () => (await triages(page)).map((e) => e.status)).toEqual(['synced']);
    expect(
      api.received.filter((r) => r.method === 'POST' && r.path.endsWith('/triages')),
    ).toHaveLength(1);
    const sent = api.received.find((r) => r.method === 'POST' && r.path.endsWith('/triages'))!;
    expect(sent.body).toMatchObject({
      suggestedZone: 'incomplete',
      confirmedZone: 'yellow',
      overrideReason: 'Clinical judgement',
    });
  });

  test('a double tap on "Yes" saves one triage', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await openToken(page, '062');
    await identity(page, '50', 'Male');
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await vitals(page, { 'Temperature (°C)': '37' });
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await page.getByRole('button', { name: 'Save triage' }).click();
    await page.getByRole('button', { name: 'Yes, this patient' }).dblclick();
    await expect(
      page.getByRole('status').filter({ hasText: 'Triage saved for token 062' }),
    ).toBeVisible();
    // Once everything queued is sent: exactly one triage queued, exactly one sent.
    await expect.poll(async () => (await triages(page)).map((e) => e.status)).toEqual(['synced']);
    expect(
      api.received.filter((r) => r.method === 'POST' && r.path.endsWith('/triages')),
    ).toHaveLength(1);
  });
});
