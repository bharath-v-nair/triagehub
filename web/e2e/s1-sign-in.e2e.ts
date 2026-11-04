import { expect, test } from '@playwright/test';
import { TEST_PIN, fakeApiFor, sessionFor, signIn } from './fake-api';

test.describe('S1 sign-in and lock', () => {
  test('signs a DEO in and opens registration', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    await expect(page).toHaveURL(/\/registration$/);
    const [sent] = api.sent('POST', '/session');
    expect(sent.body).toMatchObject({ userName: 'test.user', pin: TEST_PIN });
  });

  test('a wrong password says so without saying which part was wrong', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await page.goto('/signin');
    await page.getByLabel('Username').fill('test.user');
    await page.getByLabel('Password', { exact: true }).fill('not-the-password');
    await page.getByLabel('PIN for this device').fill(TEST_PIN);
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect(page.getByRole('alert')).toContainText('not recognised');
    await expect(page).toHaveURL(/\/signin$/);
    expect(api.signedIn).toBeNull();
  });

  test('a server that does not answer is reported as no answer, not a wrong password', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.answers.set('POST /session', () => ({ status: 0 }));
    await signIn(page);
    await expect(page.getByRole('alert')).toContainText('not responding');
  });

  test('a PIN must be 4 digits before sign-in is sent', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page, '12');
    await expect(page.getByText('Enter a 4-digit PIN')).toBeVisible();
    expect(api.sent('POST', '/session')).toHaveLength(0);
  });

  test('Lock hides the screen, survives a reload, and the PIN resumes', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO', 'Test Desk Operator');
    await signIn(page);
    await expect(page).toHaveURL(/\/registration$/);
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    await expect(page.getByLabel('Search name, UHID or phone')).toHaveCount(0);

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    await expect(page.getByLabel('Search name, UHID or phone')).toHaveCount(0);

    await page.getByRole('button', { name: /Test Desk Operator/ }).click();
    await page.getByLabel('PIN', { exact: true }).fill('0000');
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(page.getByRole('alert')).toContainText('Wrong PIN');
    await page.getByLabel('PIN', { exact: true }).fill(TEST_PIN);
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(page.getByLabel('Search name, UHID or phone')).toBeVisible();
    expect(api.sent('POST', '/session/resume').length).toBe(2);
  });

  test('a DEO signing in after a nurse on the same device lands on registration', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse', 'Test Nurse');
    await signIn(page);
    await expect(page).toHaveURL(/\/triage$/);

    const deo = sessionFor('DEO', 'Test Desk Operator');
    api.answers.set('POST /session', () => {
      api.signedIn = deo;
      return { status: 201, body: deo };
    });
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await page.getByRole('button', { name: 'Shift sign-in', exact: true }).click();
    await page.getByLabel('Username').fill('test.user');
    await page.getByLabel('Password', { exact: true }).fill('test-only-password');
    await page.getByLabel('PIN for this device').fill(TEST_PIN);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();

    await expect(page).toHaveURL(/\/registration$/);
    await expect(page.getByLabel('Search name, UHID or phone')).toBeVisible();
  });
});
