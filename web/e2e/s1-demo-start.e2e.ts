import { type Page, expect, test } from '@playwright/test';
import { type FakeApi, fakeApiFor, signIn } from './fake-api';

/**
 * Demo stacks only: GET /dev/info answers (the start page and the PIN), so a signed-out visitor lands on the start page
 * and the lock screen shows the demo PIN. Where the route does not exist (production, the fake's default 404) neither
 * happens. The start page itself is the API's (DevSignInTests; demo-start.e2e.ts against a running stack).
 */
const DEMO_INFO = { pin: '4821', startPage: '/api/v1/dev' };

async function demoStack(page: Page, api: FakeApi): Promise<void> {
  api.answers.set('GET /dev/info', () => ({ status: 200, body: DEMO_INFO }));
  // After the fake's own route, so this one answers the start page.
  await page.route('**/api/v1/dev', (route) =>
    route.fulfill({ contentType: 'text/html', body: '<!doctype html><title>Demo start</title><h1>Open a screen</h1>' }),
  );
}

test.describe('S1 on a demo stack', () => {
  test('a signed-out visitor opening the app lands on the demo start page', async ({ page }) => {
    await demoStack(page, await fakeApiFor(page, 'Nurse'));
    await page.goto('/');
    await expect(page).toHaveURL(/\/api\/v1\/dev$/);
    await expect(page.getByRole('heading', { name: 'Open a screen' })).toBeVisible();
  });

  test('the real sign-in stays one link away (?manual=1)', async ({ page }) => {
    await demoStack(page, await fakeApiFor(page, 'Nurse'));
    const asked = page.waitForResponse('**/api/v1/dev/info');
    await page.goto('/signin?manual=1');
    await expect(page.getByLabel('Username')).toBeVisible();
    await asked;
    await expect(page).toHaveURL(/\/signin\?manual=1$/);
  });

  test('the lock screen shows the demo PIN, on the names and on the PIN pad', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO', 'Test Desk Operator');
    await demoStack(page, api);
    await signIn(page, undefined, undefined, '/signin?manual=1');
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByText('Demo PIN: 4821')).toBeVisible();
    await page.getByRole('button', { name: /Test Desk Operator/ }).click();
    await expect(page.getByRole('heading', { name: 'Enter your PIN' })).toBeVisible();
    await expect(page.getByText('Demo PIN: 4821')).toBeVisible();
  });
});

test.describe('S1 in production (no demo info)', () => {
  test('a signed-out visitor stays on sign-in and the lock screen shows no PIN', async ({ page }) => {
    const api = await fakeApiFor(page, 'DEO', 'Test Desk Operator');
    const checked = page.waitForResponse('**/api/v1/dev/info');
    await page.goto('/');
    await checked;
    await expect(page).toHaveURL(/\/signin$/);
    await expect(page.getByLabel('Username')).toBeVisible();

    await signIn(page);
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByRole('heading', { name: 'Locked · patient data hidden' })).toBeVisible();
    await expect(page.getByText(/Demo PIN/)).toHaveCount(0);
    expect(api.sent('GET', '/dev/info').length).toBeGreaterThan(0);
  });
});
