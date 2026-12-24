import { expect, test } from '@playwright/test';
import { FakeApi, FakeHub, TEST_PASSWORD, TEST_PIN, sessionFor, signIn } from './fake-api';

// The app header on every staff screen (mockup shell.js topBar and strip; audit 4 Nov 2026).
test.describe('app shell', () => {
  test('the sign-in screen is not called a tour', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await page.goto('/signin');
    await expect(page.getByRole('heading', { level: 1, name: 'Sign in' })).toBeVisible();
    await expect(page.getByText(/Tour/)).toHaveCount(0);
    await expect(page.getByRole('banner').getByText('Synthetic', { exact: true })).toBeVisible();
  });

  test('a signed-in screen names the screen, the person and their role, with a clock', async ({
    page,
  }) => {
    await new FakeApi(sessionFor('DEO', 'Shabna T')).attach(page);
    await signIn(page);
    const header = page.getByRole('banner');
    await expect(header.getByRole('heading', { level: 1, name: 'Registration' })).toBeVisible();
    await expect(header.getByText('Shabna T', { exact: true })).toBeVisible();
    await expect(header.getByText('DEO · Registration desk', { exact: true })).toBeVisible();
    await expect(header.locator('time')).toHaveText(/^\d{2}:\d{2}$/);
    await expect(header.getByText(/^shift ends \d{2}:\d{2}$/)).toBeVisible();
    // On a tablet only the initials show: the person's name carries all of it.
    await expect(header.getByTestId('person')).toHaveAccessibleName(
      /^Shabna T · DEO · Registration desk · shift ends \d{2}:\d{2}$/,
    );
    await expect(header.getByRole('button', { name: 'Lock / Switch user' })).toBeVisible();
  });

  test('the lock screen hides the lock button and the person', async ({ page }) => {
    await new FakeApi(sessionFor('Nurse', 'Asha R')).attach(page);
    await signIn(page);
    await page.getByRole('button', { name: 'Lock / Switch user' }).click();
    const header = page.getByRole('banner');
    await expect(header.getByRole('heading', { level: 1, name: 'Locked' })).toBeVisible();
    await expect(page.getByRole('button', { name: 'Lock / Switch user' })).toHaveCount(0);
    await expect(header.getByText(/Tour/)).toHaveCount(0);
    await expect(header.getByText('Asha R')).toHaveCount(0);
    await page.getByRole('button', { name: /Asha R/ }).click();
    await page.getByLabel('PIN', { exact: true }).fill(TEST_PIN);
    await page.getByRole('button', { name: 'Resume' }).click();
    await expect(header.getByRole('heading', { level: 1, name: 'Triage' })).toBeVisible();
  });

  test('a tablet gets the comfortable density and the taller header; a desk the compact one', async ({
    page,
  }) => {
    for (const [role, density, height] of [
      ['Nurse', 'comfortable', 64],
      ['DEO', 'compact', 56],
    ] as const) {
      await new FakeApi(sessionFor(role)).attach(page);
      await signIn(page);
      await expect(page.locator('html')).toHaveAttribute('data-density', density);
      await expect(page.getByRole('banner').getByRole('heading', { level: 1 })).toBeVisible();
      const box = await page.getByRole('banner').boundingBox();
      expect(box?.height, role).toBe(height);
      await page.context().clearCookies();
      await page.evaluate(() => localStorage.clear());
    }
  });

  test('live updates reconnect for the next person on a shared device', async ({ page }) => {
    const api = new FakeApi(sessionFor('Nurse'));
    await api.attach(page);
    const hub = new FakeHub();
    await hub.attach(page, api);
    await signIn(page);
    const chip = page.getByRole('banner').getByTestId('live-status');
    await expect(chip).toHaveAccessibleName('Live updates: connected');

    // The server ties a hub connection to one session and closes it when another person signs in (LiveHub).
    const deo = sessionFor('DEO');
    api.answers.set('POST /session', () => {
      api.signedIn = deo;
      hub.close();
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
    await expect.poll(() => hub.connected).toBe(1);
    await expect(chip).toHaveAccessibleName('Live updates: connected');
  });

  test('a central role gets the rail of its own screens; Lock sits in the top bar', async ({
    page,
  }) => {
    await new FakeApi(sessionFor('ClinicalArchitect')).attach(page);
    await signIn(page);
    await expect(page.getByRole('heading', { level: 1, name: 'Overview' })).toBeVisible();
    const rail = page.getByRole('navigation', { name: 'Screens' });
    await expect(rail.getByRole('link')).toHaveText(['Overview', 'Safety', 'Timeline', 'Rules']);
    await expect(
      page.getByRole('banner').getByRole('button', { name: 'Lock / Switch user' }),
    ).toBeVisible();
  });

  test('a role with several screens gets the rail of its own screens, the one on show marked', async ({
    page,
  }) => {
    await new FakeApi(sessionFor('Nurse')).attach(page);
    await signIn(page);
    const rail = page.getByRole('navigation', { name: 'Screens' });
    await expect(rail.getByRole('link')).toHaveText(['Triage', 'Board', 'Handover', 'Sync', 'Training']);
    await expect(rail.getByRole('link', { name: 'Triage' })).toHaveAttribute(
      'aria-current',
      'page',
    );
    await expect(rail.getByRole('button')).toHaveCount(0);
  });

  test('the live dot says its words on hover and in its name; no storage warning with nothing to send', async ({
    page,
  }) => {
    const api = new FakeApi(sessionFor('Nurse'));
    await api.attach(page);
    const hub = new FakeHub();
    await hub.attach(page, api);
    // This browser may evict the device's saved work (hazard H7).
    await page.addInitScript(() => {
      Object.defineProperty(navigator.storage, 'persisted', {
        value: () => Promise.resolve(false),
      });
      Object.defineProperty(navigator.storage, 'persist', { value: () => Promise.resolve(false) });
    });
    await signIn(page);
    const header = page.getByRole('banner');
    const dot = header.getByTestId('live-status');
    await expect(dot).toHaveAccessibleName('Live updates: connected');
    await expect(dot).not.toContainText('Live');
    await dot.hover();
    await expect(page.getByRole('tooltip')).toHaveText('Live updates: connected');

    // Nothing waiting to send: an eviction could lose nothing, so no warning (workflow defect D3; the rule with unsent work is
    // unit-tested in storageAtRisk).
    await expect(header.getByTestId('storage-warning')).toHaveCount(0);

    // A degraded connection is never hover-only: its words stay on screen.
    api.answers.set('POST /hubs/live/negotiate', () => ({ status: 0 }));
    hub.close();
    await expect(dot).toContainText(/Not live|Offline/);
  });

  test('the UI kit specimen opens without sign-in and asks for no patient data', async ({
    page,
  }) => {
    const api = new FakeApi(sessionFor('DEO'));
    await api.attach(page);
    await page.goto('/kit');
    await expect(page.getByRole('heading', { level: 1, name: 'TriageHub UI kit' })).toBeVisible();
    await expect(page.getByRole('navigation', { name: 'Screens' })).toHaveCount(0);
    await page.waitForLoadState('networkidle');
    const paths = api.received.map((r) => `${r.method} ${r.path}`);
    expect(paths.filter((p) => !/^(GET \/session|POST \/hubs\/live\/negotiate)$/.test(p))).toEqual(
      [],
    );
  });
});
