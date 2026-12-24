import { describe, expect, it } from 'vitest';
import {
  ago,
  alertText,
  barGeometry,
  deviceGroups,
  duration,
  headline,
  linePath,
  niceMax,
  unsentText,
  type OpsDevice,
  type OpsSummary,
} from './ops';

const NOW = Date.parse('2026-11-10T04:30:00Z');
const at = (secondsAgo: number) => new Date(NOW - secondsAgo * 1000).toISOString();

const device = (over: Partial<OpsDevice>): OpsDevice => ({
  deviceId: crypto.randomUUID(),
  siteCode: 'S01',
  label: 'S01 tablet',
  kind: 'tablet',
  lastSeenAt: at(30),
  backlog: 0,
  oldestUnsentAt: null,
  storagePersisted: true,
  status: 'ok',
  ...over,
});

describe('time words', () => {
  it('says "now" under a minute, then minutes, hours and days', () => {
    expect(ago(null)).toBe('never');
    expect(ago(20)).toBe('now');
    expect(ago(4 * 60 + 59)).toBe('4 min ago');
    expect(ago(2 * 3600 + 5 * 60)).toBe('2 h 5 min ago');
    expect(ago(3 * 86400)).toBe('3 d ago');
    expect(duration(16 * 60)).toBe('16 min');
    expect(duration(65 * 60)).toBe('1 h 5 min');
    expect(duration(30)).toBe('under 1 min');
  });
});

describe('unsent commands on a device', () => {
  it('shows nothing for an empty or never reported queue, else the count and the oldest age', () => {
    expect(unsentText(device({ backlog: 0 }), NOW)).toBe('');
    expect(unsentText(device({ backlog: null }), NOW)).toBe('not reported');
    expect(unsentText(device({ backlog: 2, oldestUnsentAt: at(16 * 60) }), NOW)).toBe(
      '2 · oldest 16 min',
    );
    expect(unsentText(device({ backlog: 1, oldestUnsentAt: null }), NOW)).toBe('1 · age unknown');
  });
});

describe('device groups', () => {
  it('puts alerts first, then sending, then reporting, and keeps never-connected devices apart', () => {
    const list = [
      device({ label: 'ok', status: 'ok' }),
      device({ label: 'never', status: 'never_seen', lastSeenAt: null, backlog: null }),
      device({ label: 'alert', status: 'alert', backlog: 2, oldestUnsentAt: at(700) }),
      device({ label: 'sending', status: 'unsent', backlog: 1, oldestUnsentAt: at(60) }),
    ];
    const groups = deviceGroups(list);
    expect(groups.active.map((d) => d.label)).toEqual(['alert', 'sending', 'ok']);
    expect(groups.neverSeen.map((d) => d.label)).toEqual(['never']);
  });

  it('flags a reporting device whose storage is not protected, after those holding work', () => {
    const groups = deviceGroups([
      device({ label: 'ok' }),
      device({ label: 'evictable', storagePersisted: false }),
      device({ label: 'sending', status: 'unsent', backlog: 1, oldestUnsentAt: at(60) }),
    ]);
    expect(groups.active.map((d) => d.label)).toEqual(['sending', 'evictable', 'ok']);
  });

  it('treats an unknown status as needing action, never as fine', () => {
    const groups = deviceGroups([
      device({ label: 'odd', status: 'mystery' as never }),
      device({ label: 'ok' }),
    ]);
    expect(groups.active[0].label).toBe('odd');
  });
});

describe('alert wording', () => {
  it('tells whoever reads it what to do, for a device that went quiet', () => {
    const text = alertText({
      kind: 'device_backlog',
      deviceId: 'd',
      siteCode: 'S03',
      label: 'S03 tablet',
      deviceKind: 'tablet',
      backlog: 2,
      oldestUnsentSeconds: 16 * 60,
      notSeenSeconds: 14 * 60,
    });
    expect(text.title).toBe(
      'Call the S03 ED in-charge: triage tablet holding 2 records not yet on the server for 16 min',
    );
    expect(text.body).toBe(
      'Find S03 tablet and bring it back into Wi-Fi range; it sends by itself. Last seen 14 min ago.',
    );
  });

  it('says the device is online but stuck when it is still in touch', () => {
    const text = alertText({
      kind: 'device_backlog',
      deviceId: 'd',
      siteCode: 'S01',
      label: 'S01 tablet',
      deviceKind: 'tablet',
      backlog: 1,
      oldestUnsentSeconds: 11 * 60,
      notSeenSeconds: 20,
    });
    expect(text.title).toBe(
      'S01 tablet is online but holding 1 record not yet on the server for 11 min',
    );
    expect(text.body).toContain('Sign in again');
  });
});

describe('headline', () => {
  const base: OpsSummary = {
    generatedAt: at(0),
    scope: 'all_sites',
    health: {
      database: 'ok',
      liveUpdates: { status: 'ok', oldestPendingSeconds: 0, deadLetters: 0 },
      auditLog: { status: 'ok', checkedAt: '2026-12-10T21:00:00Z' },
    },
    requestsPerSecond: 1,
    readP95Ms: 40,
    writeP95Ms: 80,
    requests15m: 900,
    errors15m: 0,
    errorRate: 0,
    signalrConnections: 4,
    unsentCommands: 0,
    devicesWithUnsent: 0,
    oldestUnsyncedSeconds: null,
    rulesMismatches24h: 0,
    alerts: [],
    minutes: [],
    requestsBySite: [],
  };

  it('is calm when nothing needs action', () => {
    expect(headline(base)).toEqual({
      tone: 'ok',
      title: 'All clear',
      detail: 'Every device has sent everything',
    });
  });

  it('leads with the number of devices that need action', () => {
    const alert = (deviceId: string) => ({
      kind: 'device_backlog' as const,
      deviceId,
      siteCode: 'S01',
      label: 'S01 tablet',
      deviceKind: 'tablet' as const,
      backlog: 1,
      oldestUnsentSeconds: 700,
      notSeenSeconds: 650,
    });
    const alerts = [alert('a'), alert('b')];
    expect(headline({ ...base, alerts }).title).toBe('2 devices need action');
  });

  it('warns when the database is down or live updates stopped, even with no device alert', () => {
    expect(headline({ ...base, health: { ...base.health, database: 'down' } }).tone).toBe(
      'critical',
    );
    expect(
      headline({
        ...base,
        health: {
          ...base.health,
          liveUpdates: { status: 'stopped', oldestPendingSeconds: 90, deadLetters: 0 },
          auditLog: { status: 'ok', checkedAt: null },
        },
      }).title,
    ).toBe('Live updates stopped');
  });

  it.each([
    ['broken', 'critical', 'The audit log was changed'],
    ['unknown', 'warning', 'Audit log not checked'],
  ] as const)('audit log %s: %s', (status, tone, title) =>
    expect(
      headline({
        ...base,
        health: { ...base.health, auditLog: { status, checkedAt: null } },
      }),
    ).toMatchObject({ tone, title }),
  );

  it('never calls live updates fine when the server cannot say (fail safe)', () => {
    const h = headline({
      ...base,
      health: {
        ...base.health,
        liveUpdates: { status: 'unknown', oldestPendingSeconds: null, deadLetters: 0 },
        auditLog: { status: 'ok', checkedAt: null },
      },
    });
    expect(h.tone).toBe('warning');
    expect(h.title).toBe('Live updates not reporting');
  });

  it('notes commands being sent without raising an alert', () => {
    const h = headline({
      ...base,
      unsentCommands: 3,
      devicesWithUnsent: 2,
      oldestUnsyncedSeconds: 120,
    });
    expect(h.tone).toBe('ok');
    expect(h.detail).toBe(
      '3 records not yet on the server, on 2 devices; oldest 2 min · alerts at 10 min',
    );
    expect(
      headline({ ...base, unsentCommands: 1, devicesWithUnsent: 1, oldestUnsyncedSeconds: 30 })
        .detail,
    ).toBe('1 record not yet on the server, on 1 device; oldest under 1 min · alerts at 10 min');
  });
});

describe('chart geometry', () => {
  it('rounds the scale up to a readable number', () => {
    expect(niceMax(0)).toBe(10);
    expect(niceMax(7)).toBe(10);
    expect(niceMax(42)).toBe(50);
    expect(niceMax(180)).toBe(200);
    expect(niceMax(320)).toBe(400);
    expect(niceMax(575)).toBe(600);
  });

  it('places bars in equal slots, scaled to the max', () => {
    const bars = barGeometry([0, 5, 10], 300, 100, 10);
    expect(bars).toHaveLength(3);
    expect(bars[2]).toMatchObject({ height: 100, y: 0 });
    expect(bars[1]).toMatchObject({ height: 50, y: 50 });
    expect(bars[0].height).toBe(0);
  });

  it('breaks the line where a minute had no requests', () => {
    expect(linePath([10, null, 20, 30], 300, 100, 40)).toBe('M0,75 M200,50 L300,25');
  });
});
