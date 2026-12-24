import { randomUUID } from 'node:crypto';
import type { Page } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor } from './fake-api';

/** S7 live ops test data, shared by the e2e tests and the review screenshots: one source for the fake summary. */
export const MIN = 60_000;
export const ago = (ms: number) => new Date(Date.now() - ms).toISOString();

/** A fixed pseudo-random wobble, so the charts look like traffic rather than a sine wave. */
export const noise = (i: number, k: number) =>
  (((Math.sin(i * 12.9898 + k * 78.233) * 43758.5453) % 1) + 1) % 1;

export function minutes(perMinute: (i: number) => number) {
  return Array.from({ length: 60 }, (_, i) => ({
    at: new Date(Date.now() - (59 - i) * MIN).toISOString(),
    requests: perMinute(i),
    errors: i === 41 ? 2 : 0,
    readP95Ms: Math.round(70 + 60 * noise(i, 1) + (i > 50 ? 40 : 0)),
    writeP95Ms: Math.round(120 + 70 * noise(i, 2) + (i > 50 ? 60 : 0)),
  }));
}

export function summary(o: Record<string, unknown> = {}) {
  return {
    generatedAt: new Date().toISOString(),
    scope: 'all_sites',
    health: {
      database: 'ok',
      liveUpdates: { status: 'ok', oldestPendingSeconds: 0, deadLetters: 0 },
      auditLog: { status: 'ok', checkedAt: '2026-12-10T21:00:00Z' },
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

export const device = (label: string, o: Record<string, unknown> = {}) => ({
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

export const devices = () => [
  device('S01 tablet 2', { backlog: 1, oldestUnsentAt: ago(50_000), status: 'unsent' }),
  device('S01 tablet 1'),
  device('S01 desk', { kind: 'desk' }),
  device('S01 workstation', { kind: 'workstation', storagePersisted: null }),
  device('S01 display', { kind: 'display', lastSeenAt: ago(90_000) }),
  device('S02 tablet', { storagePersisted: false }),
  device('S05 tablet', { status: 'never_seen', lastSeenAt: null, backlog: null }),
  device('S06 tablet', { status: 'never_seen', lastSeenAt: null, backlog: null }),
];

export async function admin(page: Page, role = 'Admin') {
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

/** N33: a triage tablet holding 2 records for 16 min, last seen 14 min ago; the summary and devices answer for it. */
export function stuckDevice(fake: FakeApi, o: Record<string, unknown> = {}) {
  const stuck = device('S03 tablet', {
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
      ...o,
    }),
  }));
  fake.answers.set('GET /ops/devices', () => ({ status: 200, body: [stuck, ...devices()] }));
  return stuck;
}
