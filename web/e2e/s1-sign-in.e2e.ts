import { expect, test } from '@playwright/test';
import { TEST_PASSWORD, TEST_PIN, fakeApiFor, sessionFor, signIn } from './fake-api';

test.describe('S1 sign-in and lock', () => {
  test('signs a DEO in: password first, then a PIN on the keypad, then registration', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    await page.goto('/signin');
    await page.getByLabel('Username').fill('test.user');
    await page.getByLabel('Password', { exact: true }).fill(TEST_PASSWORD);
    await page.getByRole('button', { name: 'Continue' }).click();

    await expect(
      page.getByRole('heading', { name: 'Set a 4-digit PIN for this device' }),
    ).toBeVisible();
    expect(api.sent('POST', '/session')).toHaveLength(0);
    const pad = page.getByRole('group', { name: 'PIN keypad' });
    for (const d of TEST_PIN) await pad.getByRole('button', { name: d, exact: true }).click();
    await expect(page.getByRole('img', { name: '4 of 4 digits entered' })).toBeVisible();
    await page.getByRole('button', { name: 'Sign in' }).click();

    await expect(page).toHaveURL(/\/registration$/);
    const [sent] = api.sent('POST', '/session');
    expect(sent.body).toMatchObject({ userName: 'test.user', pin: TEST_PIN });
  });

  test('a device the server does not know asks for its code, then lets staff sign in', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.deviceCode = '0123456789';
    await page.goto('/signin');
    await expect(page.getByRole('heading', { name: 'Connect this device' })).toBeVisible();
    await expect(page.getByLabel('Username')).toHaveCount(0);

    await page.getByLabel('Device code').fill('1111111111');
    await page.getByLabel('Device code').press('Enter');
    await expect(page.getByRole('alert')).toContainText('not accepted');

    await page.getByLabel('Device code').fill('01234 56789');
    await page.getByRole('button', { name: 'Connect' }).click();
    await expect(page.getByLabel('Username')).toBeFocused();
    expect(api.sent('POST', '/devices/enrol').at(-1)?.body).toEqual({ code: '0123456789' });
  });

  test('a device removed while locked asks for a code, not for a PIN again', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO', 'Test Desk Operator');
    await signIn(page);
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    api.deviceCode = '0123456789';
    api.signedIn = null;
    await page.getByRole('button', { name: /Test Desk Operator/ }).click();
    await page.getByLabel('PIN', { exact: true }).fill(TEST_PIN);
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(page.getByRole('heading', { name: 'Connect this device' })).toBeVisible();

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Connect this device' })).toBeVisible();
    await page.getByLabel('Device code').fill('0123456789');
    await page.getByLabel('Device code').press('Enter');
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
  });

  test('Show password reveals what was typed', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await page.goto('/signin');
    const pass = page.getByLabel('Password', { exact: true });
    await pass.fill('abc');
    await expect(pass).toHaveAttribute('type', 'password');
    await page.getByRole('button', { name: 'Show password' }).click();
    await expect(pass).toHaveAttribute('type', 'text');
  });

  test('a wrong password says so without saying which part was wrong, and clears the PIN', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page, TEST_PIN, 'not-the-password');
    await expect(page.getByRole('alert')).toContainText('not recognised');
    await expect(page.getByLabel('Password', { exact: true })).toBeVisible();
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

  test('sign-in is not sent until the PIN has 4 digits', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    await signIn(page, '12');
    await expect(page.getByRole('button', { name: 'Enter 4 digits' })).toBeDisabled();
    expect(api.sent('POST', '/session')).toHaveLength(0);
  });

  test('Delete removes the last digit and Clear empties the PIN', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await signIn(page, '482');
    const pad = page.getByRole('group', { name: 'PIN keypad' });
    await pad.getByRole('button', { name: 'Delete last digit' }).click();
    await expect(page.getByRole('img', { name: '2 of 4 digits entered' })).toBeVisible();
    await pad.getByRole('button', { name: 'Clear' }).click();
    await expect(page.getByRole('img', { name: '0 of 4 digits entered' })).toBeVisible();
  });

  test('a central role signs in with the authenticator code and skips the PIN', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'Manager');
    await page.goto('/signin');
    await page.getByLabel('Username').fill('test.user');
    await page.getByLabel('Password', { exact: true }).fill(TEST_PASSWORD);
    await page.getByRole('button', { name: 'Central team' }).click();
    await page.getByLabel('Authenticator code').fill('123456');
    await page.getByRole('button', { name: 'Sign in' }).click();
    await expect.poll(() => api.sent('POST', '/session').length).toBe(1);
    expect(api.sent('POST', '/session')[0].body).toMatchObject({ totp: '123456' });
    expect(api.sent('POST', '/session')[0].body).not.toHaveProperty('pin');
  });

  test('the header carries a small Synthetic tag, not a full-width strip', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await page.goto('/signin');
    await expect(page.locator('header').getByText('Synthetic', { exact: true })).toBeVisible();
    await expect(page.getByText('demo only, not for clinical use')).toHaveCount(0);
  });

  test('Lock hides the screen, survives a reload, shows who is signed in, and the PIN resumes', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO', 'Test Desk Operator');
    await signIn(page);
    await expect(page).toHaveURL(/\/registration$/);
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    await expect(page.getByLabel('Search name, UHID or phone')).toHaveCount(0);

    await page.reload();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    await expect(page.getByLabel('Search name, UHID or phone')).toHaveCount(0);

    const card = page.getByRole('button', { name: /Test Desk Operator/ });
    await expect(card).toContainText(/DEO · since \d\d:\d\d/);
    await card.click();
    await expect(page.getByRole('heading', { name: 'Enter your PIN' })).toBeVisible();
    await page.getByLabel('PIN', { exact: true }).fill('0000');
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(page.getByRole('alert')).toContainText('Wrong PIN');
    await expect(page.getByRole('alert')).toContainText('4 tries left');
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
    await page.getByRole('button', { name: 'Someone else? Shift sign-in' }).click();
    await page.getByLabel('Username').fill('test.user');
    await page.getByLabel('Password', { exact: true }).fill(TEST_PASSWORD);
    await page.getByRole('button', { name: 'Continue' }).click();
    await page.getByLabel('PIN for this device', { exact: true }).fill(TEST_PIN);
    await page.getByRole('button', { name: 'Sign in', exact: true }).click();

    await expect(page).toHaveURL(/\/registration$/);
    await expect(page.getByLabel('Search name, UHID or phone')).toBeVisible();
  });

  test('the product panel shows this ED pulse as counts per zone, never a name or token', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('GET /pulse', () => ({
      status: 200,
      body: { waiting: 3, red: 2, yellow: 5, green: 8 },
    }));
    await page.goto('/signin');
    const panel = page.getByRole('banner');
    await expect(panel.getByText('In the ED now')).toBeVisible();
    await expect(panel.getByText('18 open')).toBeVisible();
    await expect(panel.getByRole('listitem').filter({ hasText: 'Red' })).toContainText('2');
    await expect(panel.getByRole('listitem').filter({ hasText: 'Waiting' })).toContainText('3');
  });

  test('each zone shows its longest wait for a doctor, Waiting its longest wait for triage, nothing when nobody waits', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('GET /pulse', () => ({
      status: 200,
      body: {
        waiting: 3,
        red: 1,
        yellow: 5,
        green: 0,
        longest: { waiting: 12, red: 4, yellow: 48, green: null },
      },
    }));
    await page.goto('/signin');
    const panel = page.getByRole('banner');
    await expect(panel.getByTestId('longest-yellow')).toHaveText('not seen 48 min');
    await expect(panel.getByTestId('longest-waiting')).toHaveText('longest 12 min');
    await expect(panel.getByTestId('longest-green')).toHaveText('');
  });

  test('a portrait tablet keeps the pulse as one line in the top band', async ({ page }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    const api = await fakeApiFor(page, 'Nurse');
    api.answers.set('GET /pulse', () => ({
      status: 200,
      body: { waiting: 3, red: 2, yellow: 5, green: 8 },
    }));
    await page.goto('/signin');
    const red = page.getByRole('banner').getByRole('listitem').filter({ hasText: 'Red' });
    await expect(red).toBeVisible();
    await expect(red).toContainText('2');
    const band = await page.getByRole('banner').evaluate((e) => e.getBoundingClientRect().height);
    expect(band).toBeLessThanOrEqual(140);
  });

  test('a device the server gives no counts (a laptop) stops asking and shows the mark alone', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    api.answers.set('GET /pulse', () => ({ status: 403, body: { code: 'pulse_not_here' } }));
    await page.goto('/signin');
    await expect(page.getByRole('banner').getByText('TriageHub')).toBeVisible();
    await expect(page.getByRole('banner').getByRole('listitem')).toHaveCount(0);
    // The page can draw before it asks, so wait for the first request; a second one would still fail the count.
    await expect.poll(() => api.sent('GET', '/pulse').length).toBeGreaterThan(0);
    expect(api.sent('GET', '/pulse')).toHaveLength(1);
  });

  test('a laptop with nobody signed in never asks for counts it may not read', async ({ page }) => {
    const api = await fakeApiFor(page, 'Analyst');
    api.answers.set('GET /session', () => ({
      status: 401,
      body: { code: 'session_required', deviceKind: 'laptop' },
    }));
    await page.goto('/signin');
    await expect(page.getByLabel('Username')).toBeVisible();
    await expect.poll(() => api.sent('GET', '/session').length).toBeGreaterThan(0);
    await page.waitForTimeout(500);
    expect(api.sent('GET', '/pulse')).toHaveLength(0);
  });

  test('without counts the panel shows no pulse at all, never made-up numbers', async ({
    page,
  }) => {
    await fakeApiFor(page, 'DEO');
    await page.goto('/signin');
    const panel = page.getByRole('banner');
    await expect(panel.getByText('TriageHub')).toBeVisible();
    await expect(panel.getByRole('listitem')).toHaveCount(0);
    await expect(panel.getByText(/open$/)).toHaveCount(0);
  });

  test('saved work the server refused for want of a session is still announced on sign-in (H19)', async ({
    page,
  }) => {
    const api = await fakeApiFor(page, 'DEO');
    await signIn(page);
    api.answers.set('POST /arrivals', () => ({ status: 401, body: { code: 'session_idle' } }));
    await page.getByRole('button', { name: /Unknown patient/ }).click();
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('40');
    await page
      .getByRole('radiogroup', { name: 'Why is the phone blank?' })
      .getByRole('radio', { name: 'Unconscious' })
      .click();
    await page
      .getByRole('radiogroup', { name: 'Why is the address blank?' })
      .getByRole('radio', { name: 'Unconscious' })
      .click();
    await page.getByRole('button', { name: /^Register and print/ }).click();
    await expect(
      page.getByText('Sign in again to send saved work. Nothing is lost.'),
    ).toBeVisible();
    await page.goto('/signin');
    await expect(page.getByRole('button', { name: 'Continue' })).toBeVisible();
    await expect(
      page.getByText('Sign in again to send saved work. Nothing is lost.'),
    ).toBeVisible();
  });
});
