import { expect, test } from '@playwright/test';
import { collectConsole, fakeApiFor, signIn } from './fake-api';

const UUID_V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;

test.describe('S2 registration', () => {
  test('registers a new patient through the outbox and shows the server token', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    const search = page.getByLabel('Search name, UHID or phone');
    await expect(search).toBeFocused();
    await search.fill('Synthetic Sajan');
    await page.getByRole('button', { name: 'New patient' }).click();
    await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Synthetic Sajan');
    await page.getByLabel('Age (years)').fill('36');
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByLabel('Phone', { exact: true }).fill('9000000001');
    await page.getByLabel('Address', { exact: true }).fill('Synthetic Lane 1');
    await page.getByRole('radio', { name: 'Ambulance' }).click();
    await page.getByRole('button', { name: 'Register', exact: true }).click();

    await expect(page.getByTestId('issued-token')).toHaveText('056');
    const [sent] = api.sent('POST', '/arrivals');
    expect(sent.headers['idempotency-key']).toMatch(UUID_V7);
    expect(sent.headers['x-staff-id']).toBe(api.account.staffId);
    expect(sent.body).toMatchObject({
      modeOfArrival: 'ambulance',
      isUnknown: false,
      newPatient: {
        name: 'Synthetic Sajan',
        sex: 'male',
        ageEstimateYears: 36,
        phone: '9000000001',
        uhid: null,
      },
    });
    expect((sent.body as { arrivalId: string }).arrivalId).toMatch(UUID_V7);
    expect(logs.join('\n')).not.toMatch(/Synthetic|9000000001/);
  });

  test('a blank phone needs a skip reason before anything is sent', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'New patient' }).click();
    await page.getByLabel('Name', { exact: true }).fill('Synthetic Asha');
    await page.getByLabel('Age (years)').fill('29');
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await page.getByLabel('Address', { exact: true }).fill('Synthetic Lane 2');
    await page.getByRole('button', { name: 'Register', exact: true }).click();
    await expect(page.getByText('Give the phone or a reason it is blank')).toBeVisible();
    expect(api.sent('POST', '/arrivals')).toHaveLength(0);

    await page.getByLabel('Why is the phone blank?').selectOption('no_phone');
    await page.getByRole('button', { name: 'Register', exact: true }).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({ phoneSkipReason: 'no_phone' });
  });

  test('an unknown patient is registered with an estimated age and a label, no name needed', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'Unknown patient' }).click();
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByLabel('Approximate age').fill('40');
    await page.getByLabel('Identifying marks').fill('Blue shirt');
    await page.getByLabel('Why is the phone blank?').selectOption('unconscious');
    await page.getByLabel('Why is the address blank?').selectOption('unconscious');
    await page.getByRole('button', { name: 'Register', exact: true }).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown male ~40',
      newPatient: { sex: 'male', ageEstimateYears: 40, identifyingMarks: 'Blue shirt' },
    });
  });

  test('picks a local search match and links the existing patient', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    const patientId = crypto.randomUUID();
    api.searchResults = [
      {
        patientId,
        uhid: 'SYN-0417-2291',
        name: 'Synthetic Meera',
        sex: 'female',
        ageYears: 52,
        source: 'local',
        masked: false,
      },
    ];
    await signIn(page);
    await page.getByLabel('Search name, UHID or phone').fill('Meera');
    await page.getByRole('button', { name: /Register arrival for Synthetic Meera/ }).click();
    await page.getByLabel('Why is the phone blank?').selectOption('not_known');
    await page.getByLabel('Why is the address blank?').selectOption('not_known');
    await page.getByRole('button', { name: 'Register', exact: true }).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    const body = api.sent('POST', '/arrivals')[0].body as Record<string, unknown>;
    expect(body['patientId']).toBe(patientId);
    expect(body['newPatient']).toBeFalsy();
  });

  test('an eHealth timeout is shown and registration goes on', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.directoryAvailable = false;
    await signIn(page);
    await page.getByLabel('Search name, UHID or phone').fill('Nobody');
    await expect(page.getByText('eHealth did not answer')).toBeVisible();
    await expect(page.getByRole('button', { name: 'New patient' })).toBeEnabled();
  });

  test('a double tap on Register sends one arrival', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'Unknown patient' }).click();
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await page.getByLabel('Approximate age').fill('30');
    await page.getByLabel('Why is the phone blank?').selectOption('unconscious');
    await page.getByLabel('Why is the address blank?').selectOption('unconscious');
    await page.getByRole('button', { name: 'Register', exact: true }).dblclick();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')).toHaveLength(1);
  });

  test('a failed search says so and never reads as "no match"', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('GET /patients/search', () => ({ status: 500, body: { status: 500 } }));
    await signIn(page);
    await page.getByLabel('Search name, UHID or phone').fill('Meera');
    await expect(page.getByText('Search failed')).toBeVisible();
    await expect(page.getByText('No match. Register as a new patient')).toHaveCount(0);
    await expect(page.getByText('0 found')).toHaveCount(0);
  });
});
