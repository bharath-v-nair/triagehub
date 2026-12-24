import { type Page, expect, test } from '@playwright/test';
import { signIn } from './fake-api';
import { HOSPITAL } from './hospital-data';
import { admin, devices, stuckDevice, summary } from './ops-data';
import { smallText } from './text-size';

/** Committed with the PR when run with SCREENSHOTS=1. */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({
        path: `docs/screenshots/${name}-${test.info().project.name}.png`,
        fullPage: true,
      })
    : Promise.resolve();

test.describe('S7 live ops', () => {
  test('all clear: figures against their targets, the last hour, and devices holding work first', async ({
    page,
  }) => {
    const fake = await admin(page);
    await signIn(page);
    await expect(page).toHaveURL(/\/ops$/);
    await expect(page.getByRole('heading', { name: 'All clear' })).toBeVisible();
    await expect(
      page.getByText(
        '1 record not yet on the server, on 1 device; oldest under 1 min · alerts at 10 min',
      ),
    ).toBeVisible();
    await expect(page.getByText('target under 300 ms')).toBeVisible();
    // DESIGN.md: no text under 14 px on a laptop.
    expect(await smallText(page.locator('th-ops-screen'))).toEqual([]);
    // Roles that never save offline do not see the storage warning (only clinical devices queue work).
    await expect(page.getByText('Storage not protected')).toHaveCount(0);
    await expect(page.getByText('All 7 sites')).toBeVisible();
    const rows = page.locator('.devices tbody tr');
    await expect(rows.first()).toContainText('S01 tablet 2');
    await expect(rows.first()).toContainText('Sending');
    await expect(page.locator('.devices tbody tr', { hasText: 'S02 tablet' })).toContainText(
      'Check storage',
    );
    // Work stuck on a device can be lost, so the devices come before the traffic charts.
    const devicesTop = await page
      .locator('.devices')
      .evaluate((e) => e.getBoundingClientRect().top);
    const chartsTop = await page.locator('.charts').evaluate((e) => e.getBoundingClientRect().top);
    expect(devicesTop).toBeLessThan(chartsTop);
    // Seeded devices that never connected stay out of the table, one click away.
    await expect(page.getByText('2 registered devices have never connected')).toBeVisible();
    await expect(page.locator('.devices tbody')).not.toContainText('S05 tablet');
    // Every API call from this laptop says what it holds unsent (N33).
    const polls = fake.sent('GET', '/ops/summary');
    expect(polls.length).toBeGreaterThan(0);
    expect(polls[0].headers['x-sync-backlog']).toBe('0');
    await shot(page, 's7-ops');
  });

  test('N33: a device whose oldest unsent command is 10 minutes old leads the screen with who to call', async ({
    page,
  }) => {
    const fake = await admin(page);
    stuckDevice(fake);
    await signIn(page);
    const alert = page.getByRole('list', { name: 'Devices that need action' }).getByRole('alert');
    await expect(alert.getByRole('heading')).toHaveText(
      'Call the S03 ED in-charge: triage tablet holding 2 records not yet on the server for 16 min',
    );
    await expect(alert).toContainText(
      'bring it back into Wi-Fi range; it sends by itself. Last seen 14 min ago.',
    );
    const first = page.locator('.devices tbody tr').first();
    await expect(first).toContainText('S03 tablet');
    await expect(first).toContainText('Needs action');
    await expect(first).toContainText('2 · oldest 16 min');
    expect(await smallText(page.locator('th-ops-screen'))).toEqual([]);
    await shot(page, 's7-ops-alert');
  });

  test('a failed load says so and keeps nothing that looks current', async ({ page }) => {
    const fake = await admin(page);
    fake.answers.set('GET /ops/summary', () => ({
      status: 500,
      body: { status: 500, code: 'boom' },
    }));
    await signIn(page);
    await expect(page.getByText('The ops figures did not load')).toBeVisible();
    // The admin is the person who fixes it: the screen says where to look next.
    await expect(page.getByRole('link', { name: 'API health page' })).toHaveAttribute(
      'href',
      '/health/ready',
    );
    expect(await smallText(page.locator('th-ops-screen'))).toEqual([]);
    await expect(page.getByRole('heading', { name: 'All clear' })).toHaveCount(0);
  });

  test("a hospital manager sees their own site's devices", async ({ page }) => {
    const fake = await admin(page, 'HospitalManager');
    fake.answers.set('GET /ops/summary', () => ({ status: 200, body: summary({ scope: 'site' }) }));
    fake.answers.set('GET /ops/devices', () => ({
      status: 200,
      body: devices().filter((d) => d.siteCode === 'S01'),
    }));
    fake.answers.set('GET /hospital/today', () => ({ status: 200, body: HOSPITAL }));
    await signIn(page);
    await expect(page).toHaveURL(/\/hospital$/);
    await page
      .getByRole('navigation', { name: 'Screens' })
      .getByRole('link', { name: 'Live ops' })
      .click();
    await expect(page).toHaveURL(/\/ops$/);
    await expect(page.getByText('Site S01')).toBeVisible();
  });
});
