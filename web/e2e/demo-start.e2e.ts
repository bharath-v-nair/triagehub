import { type Browser, type Page, expect, test } from '@playwright/test';

/**
 * The demo start page against a RUNNING demo stack (playwright.demo.config.ts; CI's compose job): a signed-out visitor
 * lands on it, and each button opens its screen already signed in (or paired, for the two TVs). Every test is a fresh
 * browser, so a fresh device. SCREENSHOTS=1 saves the start page at laptop and phone sizes for the PR.
 */
const START = /\/api\/v1\/dev$/;

async function fresh(browser: Browser, viewport = { width: 1440, height: 900 }): Promise<Page> {
  const context = await browser.newContext({ viewport });
  return context.newPage();
}

const SCREENS: { button: string; url: RegExp; title: RegExp }[] = [
  { button: 'Registration desk', url: /\/registration$/, title: /Registration/ },
  { button: 'Triage nurse', url: /\/triage$/, title: /Triage/ },
  { button: 'Doctor', url: /\/board$/, title: /Zone board/ },
  { button: 'Staff wall TV', url: /\/wall$/, title: /Staff wall board/ },
  { button: 'Waiting-room TV', url: /\/display$/, title: /Display/ },
  { button: 'Seven-site overview', url: /\/overview$/, title: /Seven-site overview/ },
];

test.describe('demo start page', () => {
  test('a signed-out visitor lands on it: six screens, one window is one device, the command, the PIN', async ({ browser }) => {
    const page = await fresh(browser);
    await page.goto('/');
    await expect(page).toHaveURL(START);
    await expect(page.getByRole('heading', { level: 1, name: 'Open a screen' })).toBeVisible();
    for (const s of SCREENS) await expect(page.getByRole('button', { name: new RegExp(`^${s.button}`) })).toBeVisible();
    await expect(page.getByRole('heading', { name: 'One browser window is one device' })).toBeVisible();
    await expect(page.getByText('deploy/demo/open-ed.sh --all')).toBeVisible();
    await expect(page.getByText('4821')).toBeVisible();
    await expect(page.getByRole('link', { name: 'Use the real sign-in screen instead' })).toHaveAttribute('href', '/signin?manual=1');

    if (process.env['SCREENSHOTS']) {
      await page.screenshot({ path: 'docs/screenshots/demo-start-laptop.png', fullPage: true });
      const phone = await fresh(browser, { width: 390, height: 844 });
      await phone.goto('/api/v1/dev');
      await phone.screenshot({ path: 'docs/screenshots/demo-start-phone.png', fullPage: true });
    }
  });

  for (const s of SCREENS) {
    test(`one click on "${s.button}" opens its screen, signed in`, async ({ browser }) => {
      const page = await fresh(browser);
      await page.goto('/api/v1/dev');
      await page.getByRole('button', { name: new RegExp(`^${s.button}`) }).click();
      await expect(page).toHaveURL(s.url, { timeout: 20_000 });
      await expect(page).toHaveTitle(s.title);
      await expect(page.getByLabel('Username')).toHaveCount(0);
    });
  }

  test('each TV is paired as its own kind: the waiting-room TV never reads the staff wall board', async ({ browser }) => {
    const page = await fresh(browser);
    await page.goto('/api/v1/dev');
    await page.getByRole('button', { name: /^Waiting-room TV/ }).click();
    await expect(page).toHaveURL(/\/display$/, { timeout: 20_000 });
    await expect(page.getByRole('region', { name: 'Yellow waiting', exact: true })).toBeVisible({ timeout: 20_000 });
    expect((await page.request.get('/api/v1/display')).status()).toBe(200);
    expect((await page.request.get('/api/v1/wall-board')).status()).not.toBe(200);
  });

  test('a second screen in the same window replaces the first; the lock screen shows the demo PIN', async ({ browser }) => {
    const page = await fresh(browser);
    await page.goto('/api/v1/dev');
    await page.getByRole('button', { name: /^Staff wall TV/ }).click();
    await expect(page).toHaveURL(/\/wall$/, { timeout: 20_000 });
    await page.goto('/api/v1/dev');
    await page.getByRole('button', { name: /^Triage nurse/ }).click();
    await expect(page).toHaveURL(/\/triage$/, { timeout: 20_000 });
    expect((await page.request.get('/api/v1/wall-board')).status()).not.toBe(200);

    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    await expect(page.getByText('Demo PIN: 4821')).toBeVisible();
    await page.getByRole('button', { name: /Nurse/ }).first().click();
    await page.getByLabel('PIN', { exact: true }).fill('4821');
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(page.getByText('Demo PIN: 4821')).toHaveCount(0);
    await expect(page).toHaveURL(/\/triage$/);
  });

  test('a nurse window that becomes the waiting-room TV leaves the nurse screen and shows the TV', async ({ browser }) => {
    const page = await fresh(browser);
    await page.goto('/api/v1/dev');
    await page.getByRole('button', { name: /^Triage nurse/ }).click();
    await expect(page).toHaveURL(/\/triage$/, { timeout: 20_000 });
    await page.goto('/api/v1/dev');
    await page.getByRole('button', { name: /^Waiting-room TV/ }).click();
    await expect(page).toHaveURL(/\/display$/, { timeout: 20_000 });
    await expect(page.getByRole('region', { name: 'Yellow waiting', exact: true })).toBeVisible({ timeout: 20_000 });
    // Reloaded on the old nurse address, the TV still moves to its own screen.
    await page.goto('/triage');
    await expect(page).toHaveURL(/\/display$/, { timeout: 20_000 });
  });
});
