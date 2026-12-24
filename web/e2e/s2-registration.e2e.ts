import { type Page, expect, test } from '@playwright/test';
import { collectConsole, fakeApiFor, signIn } from './fake-api';

const UUID_V7 = /^[0-9a-f]{8}-[0-9a-f]{4}-7[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/;
const registerButton = (page: Page) => page.getByRole('button', { name: /^Register and print/ });
const search = (page: Page) => page.getByLabel('Search name, UHID or phone');
/** Picks why the phone or address is blank (the chips shown under a blank field). */
const blankBecause = (page: Page, field: 'phone' | 'address', reason: string) =>
  page
    .getByRole('radiogroup', { name: `Why is the ${field} blank?` })
    .getByRole('radio', { name: reason, exact: true })
    .click();

function localPatient(name: string, uhid: string) {
  return {
    patientId: crypto.randomUUID(),
    uhid,
    name,
    sex: 'female',
    ageYears: 52,
    source: 'local',
    masked: false,
  };
}

test.describe('S2 registration', () => {
  test('registers a new patient through the outbox and shows the server token', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await expect(search(page)).toBeFocused();
    await search(page).fill('Synthetic Sajan');
    await page.getByRole('button', { name: 'New patient' }).click();
    await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Synthetic Sajan');
    await page.getByLabel('Age (years)').fill('36');
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByLabel('Phone', { exact: true }).fill('9000000001');
    await page.getByLabel('Address', { exact: true }).fill('Synthetic Lane 1');
    await page.getByRole('radio', { name: 'Ambulance' }).click();
    await registerButton(page).click();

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

  test('after registering: the slip is previewed in the page and the arrival heads "Registered today"', async ({
    page,
  }) => {
    await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'Unknown patient' }).click();
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('30');
    await blankBecause(page, 'phone', 'Unconscious');
    await blankBecause(page, 'address', 'Unconscious');
    await registerButton(page).click();

    await expect(page.getByTestId('issued-token')).toHaveText('056');
    const slip = page.frameLocator('iframe[title="Token slip preview"]');
    await expect(slip.locator('[data-slip-token]')).toHaveText('056');
    await expect(page.getByRole('button', { name: 'Print again' })).toBeVisible();
    const today = page.getByRole('region', { name: 'Registered today' });
    await expect(today.getByRole('row').nth(1)).toContainText('056');
    await expect(today.getByRole('row').nth(1)).toContainText('Unknown female ~30');

    await page.keyboard.press('Escape');
    await expect(search(page)).toBeFocused();
    await expect(page.getByTestId('issued-token')).toHaveCount(0);
    await expect(today.getByRole('row').nth(1)).toContainText('056');
  });

  test('a blank phone needs a skip reason before anything is sent', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'New patient' }).click();
    await page.getByLabel('Name', { exact: true }).fill('Synthetic Asha');
    await page.getByLabel('Age (years)').fill('29');
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await page.getByLabel('Address', { exact: true }).fill('Synthetic Lane 2');
    await registerButton(page).click();
    await expect(page.getByText('Give the phone or a reason it is blank')).toBeVisible();
    expect(api.sent('POST', '/arrivals')).toHaveLength(0);

    await blankBecause(page, 'phone', 'Has none');
    await registerButton(page).click();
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
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('40');
    await page.getByLabel('Identifying marks').fill('Blue shirt');
    await blankBecause(page, 'phone', 'Unconscious');
    await blankBecause(page, 'address', 'Unconscious');
    await registerButton(page).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown male ~40',
      newPatient: { sex: 'male', ageEstimateYears: 40, identifyingMarks: 'Blue shirt' },
    });
  });

  test('an unknown patient\'s sex can be "Not sure"', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'Unknown patient' }).click();
    const sex = page.getByRole('radiogroup', { name: 'Sex' });
    await expect(sex.getByRole('radio', { name: 'Other', exact: true })).toHaveCount(0);
    await sex.getByRole('radio', { name: 'Not sure', exact: true }).click();
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('40');
    await expect(page.getByRole('heading', { name: 'Unknown ~40', exact: true })).toBeVisible();
    await blankBecause(page, 'phone', 'Unconscious');
    await blankBecause(page, 'address', 'Unconscious');
    await registerButton(page).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      unknownLabel: 'Unknown ~40',
      newPatient: { sex: 'other' },
    });
  });

  test('picks a local search match and links the existing patient', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    const meera = localPatient('Synthetic Meera', 'SYN-0417-2291');
    api.searchResults = [meera];
    await signIn(page);
    await search(page).fill('Meera');
    await page.getByRole('option', { name: /Synthetic Meera/ }).click();
    await blankBecause(page, 'phone', 'Not known');
    await blankBecause(page, 'address', 'Not known');
    await registerButton(page).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    const body = api.sent('POST', '/arrivals')[0].body as Record<string, unknown>;
    expect(body['patientId']).toBe(meera.patientId);
    expect(body['newPatient']).toBeFalsy();
  });

  test('"/" goes to the search, arrows choose a match and Enter opens it', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.searchResults = [
      localPatient('Synthetic Meera A', 'SYN-0001'),
      localPatient('Synthetic Meera B', 'SYN-0002'),
    ];
    await signIn(page);
    await page.getByRole('button', { name: 'New patient' }).focus();
    await page.keyboard.press('/');
    await expect(search(page)).toBeFocused();
    await expect(search(page)).toHaveValue('');
    await page.keyboard.type('Meera');
    const options = page.getByRole('option');
    await expect(options).toHaveCount(2);
    await expect(options.nth(0)).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('ArrowDown');
    await expect(options.nth(1)).toHaveAttribute('aria-selected', 'true');
    await expect(search(page)).toHaveAttribute('aria-activedescendant', /.+/);
    await page.keyboard.press('ArrowUp');
    await page.keyboard.press('ArrowDown');
    await page.keyboard.press('Enter');
    await expect(page.getByRole('heading', { name: /Synthetic Meera B/ })).toBeVisible();
    await expect(page.getByText('UHID SYN-0002', { exact: true })).toBeVisible();
  });

  test('Esc closes an untouched form at once; a filled one asks for a second Esc', async ({
    page,
  }) => {
    await fakeApiFor(page, 'DEO');
    await signIn(page);
    await expect(search(page)).toBeFocused();
    await page.keyboard.press('F2');
    await expect(page.getByLabel('Name', { exact: true })).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(page.getByLabel('Name', { exact: true })).toHaveCount(0);
    await expect(search(page)).toBeFocused();

    await page.keyboard.press('F2');
    await page.getByLabel('Name', { exact: true }).fill('Synthetic Kiran');
    await page.keyboard.press('Escape');
    await expect(page.getByText('Press Esc again to discard')).toBeVisible();
    // Any other key disarms it: the next Esc only asks again.
    await page.keyboard.press('Shift');
    await expect(page.getByText('Press Esc again to discard')).toHaveCount(0);
    await page.keyboard.press('Escape');
    await expect(page.getByLabel('Name', { exact: true })).toHaveValue('Synthetic Kiran');
    await page.keyboard.press('Escape');
    await expect(page.getByLabel('Name', { exact: true })).toHaveCount(0);
  });

  test('F4 registers a no-signs-of-life arrival for the doctor, with no zone', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await expect(search(page)).toBeFocused();
    await page.keyboard.press('F4');
    const dialog = page.getByRole('dialog', { name: /No signs of life/ });
    await expect(dialog).toBeVisible();
    await expect(dialog.getByLabel('Approximate age')).toBeFocused();
    await expect(dialog.getByRole('radio', { name: 'Not sure' })).toHaveAttribute(
      'aria-checked',
      'true',
    );
    await dialog.getByRole('button', { name: /^Register for the doctor/ }).click();
    await expect(dialog.getByText('Age 0 to 120')).toBeVisible();
    expect(api.sent('POST', '/arrivals')).toHaveLength(0);

    await dialog.getByLabel('Approximate age').fill('25');
    await dialog.getByRole('radio', { name: 'Male', exact: true }).click();
    await dialog.getByRole('radio', { name: 'Police' }).click();
    await dialog.getByRole('button', { name: /^Register for the doctor/ }).click();
    await expect(dialog).toHaveCount(0);
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      isUnknown: true,
      broughtDeadAwaitingDoctor: true,
      modeOfArrival: 'police',
      phoneSkipReason: 'not_known',
      addressSkipReason: 'not_known',
      newPatient: { sex: 'male', ageEstimateYears: 25 },
    });
    const today = page.getByRole('region', { name: 'Registered today' });
    await expect(today.getByRole('row').nth(1)).toContainText('No signs of life');
  });

  test('F4, the age and Enter register at once (sex not sure)', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await expect(search(page)).toBeFocused();
    await page.keyboard.press('F4');
    await page.keyboard.type('60');
    await page.keyboard.press('Enter');
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      isUnknown: true,
      unknownLabel: 'Unknown ~60',
      broughtDeadAwaitingDoctor: true,
      newPatient: { sex: 'other', ageEstimateYears: 60 },
    });
  });

  test('Retry runs the search again after an eHealth timeout', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.directoryAvailable = false;
    await signIn(page);
    await search(page).fill('Rajan');
    await expect(page.getByText('eHealth did not answer')).toBeVisible();
    api.directoryAvailable = true;
    api.searchResults = [localPatient('Synthetic Rajan', 'SYN-0003')];
    await page.getByRole('button', { name: 'Retry' }).click();
    await expect(page.getByText('eHealth did not answer')).toHaveCount(0);
    await expect(page.getByRole('option', { name: /Synthetic Rajan/ })).toBeVisible();
    const searches = api.sent('POST', '/patients/search');
    expect(searches).toHaveLength(2);
    expect((searches[0].body as { q: string }).q).toBeTruthy();
  });

  test('Esc closes the F4 dialog without registering', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: /No signs of life/ }).click();
    await page.keyboard.press('Escape');
    await expect(page.getByRole('dialog')).toHaveCount(0);
    expect(api.sent('POST', '/arrivals')).toHaveLength(0);
  });

  test('the Register button stays on screen while the form scrolls', async ({ page }) => {
    await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'New patient' }).click();
    await expect(registerButton(page)).toBeInViewport({ ratio: 1 });
    await page.getByLabel('Brought by (name)').scrollIntoViewIfNeeded();
    await expect(registerButton(page)).toBeInViewport({ ratio: 1 });
    const fit = await page.evaluate(() => ({
      page: document.documentElement.scrollHeight,
      window: innerHeight,
      header: document.querySelector('header')?.getBoundingClientRect().height,
      desk: document.querySelector('th-registration-screen')?.getBoundingClientRect().height,
      notices: document.querySelector('.notices')?.getBoundingClientRect().height,
    }));
    expect(fit.page, JSON.stringify(fit)).toBeLessThanOrEqual(fit.window);
  });

  test('an eHealth timeout is shown and registration goes on', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.directoryAvailable = false;
    await signIn(page);
    await search(page).fill('Nobody');
    await expect(page.getByText('eHealth did not answer')).toBeVisible();
    await expect(page.getByRole('button', { name: 'New patient' })).toBeEnabled();
  });

  test('a double tap on Register sends one arrival', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'Unknown patient' }).click();
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('30');
    await blankBecause(page, 'phone', 'Unconscious');
    await blankBecause(page, 'address', 'Unconscious');
    await registerButton(page).dblclick();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')).toHaveLength(1);
  });

  test('the blank reasons show only while the field is blank, and arrows pick one', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await page.getByRole('button', { name: 'New patient' }).click();
    const phoneWhy = page.getByRole('radiogroup', { name: 'Why is the phone blank?' });
    await expect(phoneWhy).toBeVisible();
    await page.getByLabel('Phone', { exact: true }).fill('9000000002');
    await expect(phoneWhy).toHaveCount(0);

    await page.getByLabel('Address', { exact: true }).focus();
    await page.keyboard.press('Tab');
    const addressWhy = page.getByRole('radiogroup', { name: 'Why is the address blank?' });
    await expect(addressWhy.getByRole('radio', { name: 'Has none' })).toBeFocused();
    await page.keyboard.press('ArrowRight');
    await page.keyboard.press('ArrowRight');
    await expect(addressWhy.getByRole('radio', { name: 'Unconscious' })).toBeFocused();
    await expect(addressWhy.getByRole('radio', { name: 'Unconscious' })).toHaveAttribute(
      'aria-checked',
      'true',
    );
    await page.getByLabel('Name', { exact: true }).fill('Synthetic Devi');
    await page.getByLabel('Age (years)').fill('41');
    await page.getByRole('radio', { name: 'Female', exact: true }).click();
    await registerButton(page).click();
    await expect(page.getByTestId('issued-token')).toBeVisible();
    expect(api.sent('POST', '/arrivals')[0].body).toMatchObject({
      addressSkipReason: 'unconscious',
      phoneSkipReason: null,
    });
  });

  test('a failed search says so and never reads as "no match"', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('POST /patients/search', () => ({ status: 500, body: { status: 500 } }));
    await signIn(page);
    await search(page).fill('Meera');
    await expect(page.getByText('Search failed')).toBeVisible();
    await expect(page.getByText(/No match/)).toHaveCount(0);
    await expect(page.getByText(/^0 found/)).toHaveCount(0);
  });
});
