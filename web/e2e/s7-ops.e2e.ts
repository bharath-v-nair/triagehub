import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';

/** Committed with the PR when run with SCREENSHOTS=1. */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({
        path: `docs/screenshots/${name}-${test.info().project.name}.png`,
        fullPage: true,
      })
    : Promise.resolve();

const MIN = 60_000;
const ago = (ms: number) => new Date(Date.now() - ms).toISOString();

/** A fixed pseudo-random wobble, so the charts look like traffic rather than a sine wave. */
const noise = (i: number, k: number) =>
  (((Math.sin(i * 12.9898 + k * 78.233) * 43758.5453) % 1) + 1) % 1;

function minutes(perMinute: (i: number) => number) {
  return Array.from({ length: 60 }, (_, i) => ({
    at: new Date(Date.now() - (59 - i) * MIN).toISOString(),
    requests: perMinute(i),
    errors: i === 41 ? 2 : 0,
    readP95Ms: Math.round(70 + 60 * noise(i, 1) + (i > 50 ? 40 : 0)),
    writeP95Ms: Math.round(120 + 70 * noise(i, 2) + (i > 50 ? 60 : 0)),
  }));
}

function summary(o: Record<string, unknown> = {}) {
  return {
    generatedAt: new Date().toISOString(),
    scope: 'all_sites',
    health: {
      database: 'ok',
      liveUpdates: { status: 'ok', oldestPendingSeconds: 0, deadLetters: 0 },
    },
    requestsPerSecond: 1.4,
    readP95Ms: 64,
    writeP95Ms: 138,
    requests15m: 1260,
    errors15m: 1,
    errorRate: 0.0008,
    signalrConnections: 14,
    unsentCommands: 1,
    devicesWithUnsent: 1,
    oldestUnsyncedSeconds: 50,
    rulesMismatches24h: 0,
    alerts: [],
    minutes: minutes((i) => Math.round(55 + 30 * noise(i, 3) + (i > 48 ? 70 : 0))),
    requestsBySite: [
      ['S01', 1180],
      ['S02', 412],
      ['S03', 288],
      ['S04', 351],
      ['S05', 197],
      ['S06', 233],
      ['S07', 164],
    ].map(([siteCode, last15m]) => ({
      siteCode,
      lastMinute: Math.round(Number(last15m) / 15),
      last15m,
    })),
    ...o,
  };
}

const device = (label: string, o: Record<string, unknown> = {}) => ({
  deviceId: randomUUID(),
  siteCode: label.slice(0, 3),
  label,
  kind: 'tablet',
  lastSeenAt: ago(20_000),
  backlog: 0,
  oldestUnsentAt: null,
  storagePersisted: true,
  status: 'ok',
  ...o,
});

const devices = () => [
  device('S01 tablet 2', { backlog: 1, oldestUnsentAt: ago(50_000), status: 'unsent' }),
  device('S01 tablet 1'),
  device('S01 desk', { kind: 'desk' }),
  device('S01 workstation', { kind: 'workstation', storagePersisted: null }),
  device('S01 display', { kind: 'display', lastSeenAt: ago(90_000) }),
  device('S02 tablet', { storagePersisted: false }),
  device('S05 tablet', { status: 'never_seen', lastSeenAt: null, backlog: null }),
  device('S06 tablet', { status: 'never_seen', lastSeenAt: null, backlog: null }),
];

async function admin(page: Page, role = 'Admin') {
  const fake = new FakeApi({
    ...sessionFor(role, role === 'Admin' ? 'Test Admin' : 'Test Manager'),
    deviceKind: 'laptop',
  });
  fake.answers.set('GET /ops/summary', () => ({ status: 200, body: summary() }));
  fake.answers.set('GET /ops/devices', () => ({ status: 200, body: devices() }));
  await fake.attach(page);
  await new FakeHub().attach(page, fake);
  return fake;
}

test.describe('S7 live ops', () => {
  test('all clear: figures against their targets, the last hour, and devices holding work first', async ({
    page,
  }) => {
    const fake = await admin(page);
    await signIn(page);
    await expect(page).toHaveURL(/\/ops$/);
    await expect(page.getByRole('heading', { name: 'All clear' })).toBeVisible();
    await expect(
      page.getByText('1 unsent on 1 device, oldest under 1 min · alerts at 10 min'),
    ).toBeVisible();
    await expect(page.getByText('95% under this · target 300')).toBeVisible();
    // Roles that never save offline do not see the storage warning (only clinical devices queue work).
    await expect(page.getByText('Storage not protected')).toHaveCount(0);
    await expect(page.getByText('All 7 sites')).toBeVisible();
    const rows = page.locator('.devices tbody tr');
    await expect(rows.first()).toContainText('S01 tablet 2');
    await expect(rows.first()).toContainText('Sending');
    await expect(page.locator('.devices tbody tr', { hasText: 'S02 tablet' })).toContainText(
      'Check storage',
    );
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
    const stuck = device('S03 tablet', {
      siteCode: 'S03',
      backlog: 2,
      oldestUnsentAt: ago(16 * MIN),
      lastSeenAt: ago(14 * MIN),
      status: 'alert',
    });
    fake.answers.set('GET /ops/summary', () => ({
      status: 200,
      body: summary({
        unsentCommands: 3,
        devicesWithUnsent: 2,
        oldestUnsyncedSeconds: 960,
        alerts: [
          {
            kind: 'device_backlog',
            deviceId: stuck.deviceId,
            siteCode: 'S03',
            label: 'S03 tablet',
            deviceKind: 'tablet',
            backlog: 2,
            oldestUnsentSeconds: 960,
            notSeenSeconds: 840,
          },
        ],
      }),
    }));
    fake.answers.set('GET /ops/devices', () => ({ status: 200, body: [stuck, ...devices()] }));
    await signIn(page);
    const alert = page.getByRole('list', { name: 'Devices that need action' }).getByRole('alert');
    await expect(alert.getByRole('heading')).toHaveText(
      'Call the S03 ED in-charge: triage tablet holding 2 records not yet on the server (16 min)',
    );
    await expect(alert).toContainText(
      'bring it back into Wi-Fi range; it sends by itself. Last seen 14 min ago.',
    );
    const first = page.locator('.devices tbody tr').first();
    await expect(first).toContainText('S03 tablet');
    await expect(first).toContainText('Needs action');
    await expect(first).toContainText('2 · oldest 16 min');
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
    await expect(page.getByRole('heading', { name: 'All clear' })).toHaveCount(0);
  });

  test("a hospital manager sees their own site's devices", async ({ page }) => {
    const fake = await admin(page, 'HospitalManager');
    fake.answers.set('GET /ops/summary', () => ({ status: 200, body: summary({ scope: 'site' }) }));
    fake.answers.set('GET /ops/devices', () => ({
      status: 200,
      body: devices().filter((d) => d.siteCode === 'S01'),
    }));
    await signIn(page);
    await expect(page).toHaveURL(/\/ops$/);
    await expect(page.getByText('Site S01')).toBeVisible();
  });
});
