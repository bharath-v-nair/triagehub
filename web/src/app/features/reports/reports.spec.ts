import { describe, expect, it } from 'vitest';
import {
  dayBars,
  detailNote,
  periodText,
  recipientsOf,
  share,
  switchText,
  type SiteReport,
} from './reports';

describe('the period in words', () => {
  it.each([
    ['daily', '2026-11-09', '2026-11-09', 'Mon, 9 Nov 2026'],
    ['weekly', '2026-11-02', '2026-11-08', '2 Nov to 8 Nov 2026'],
    ['weekly', '2026-12-28', '2027-01-03', '28 Dec 2026 to 3 Jan 2027'],
    ['monthly', '2026-10-01', '2026-10-31', 'October 2026'],
    ['funder', '2026-10-01', '2026-10-31', 'October 2026'],
  ] as const)('%s from %s', (kind, from, to, text) =>
    expect(periodText({ kind, from, to })).toBe(text),
  );
});

it('a share is never rounded up to all, and unknown is not a number', () => {
  expect(share(199, 200)).toBe('99%');
  expect(share(200, 200)).toBe('100%');
  expect(share(null, 200)).toBe('–');
  expect(share(0, 0)).toBe('–');
});

it('says so when the detail comes from fewer records than arrivals', () => {
  const report = (rows: number) => ({ arrivals: 3120, figures: { arrivals: rows } }) as SiteReport;
  expect(detailNote(report(156))).toBe(
    'Only 156 of 3,120 arrivals have a full record here. All other counts and waits come from those 156; re-triage covers all.',
  );
  expect(detailNote(report(3120))).toBeNull();
});

describe('a switch against the plan', () => {
  const site = (plannedSwitch: string | null, planNow: string | null, switched: string | null) => ({
    siteCode: 'S01',
    siteName: '',
    plannedSwitch,
    planNow,
    switched,
    arrivals: 0,
    arrivalsToDate: 0,
    triaged: 0,
    complete: null,
    daysWithArrivals: 0,
  });
  it.each([
    ['2026-10-05', '2026-10-05', '2026-10-05', 'Switched, as planned'],
    ['2026-10-05', '2026-10-12', '2026-10-12', 'Switched, 7 d late'],
    ['2026-10-05', '2026-10-05', '2026-10-03', 'Switched, 2 d early'],
    ['2026-10-05', '2026-10-05', null, 'Planned day passed, no switch recorded'],
    ['2026-10-05', '2026-11-20', null, 'Not yet'],
    [null, null, null, 'No date planned'],
  ])('planned %s, now %s, switched %s', (planned, now, switched, text) =>
    expect(switchText(site(planned, now, switched), '2026-10-31')).toBe(text),
  );
});

it('hospital figures are never offered to the funder', () => {
  expect(recipientsOf('monthly')).not.toContain('funder');
  expect(recipientsOf('funder')).toEqual(['funder']);
});

it('days scale to the busiest one, and no arrivals divide by nothing', () => {
  expect(
    dayBars([
      { day: '2026-11-01', arrivals: 50 },
      { day: '2026-11-02', arrivals: 100 },
      { day: '2026-11-03', arrivals: 60 },
    ]).map((b) => [b.pct, b.mark]),
  ).toEqual([
    [50, true],
    [100, true],
    [60, false],
  ]);
  expect(dayBars([{ day: '2026-11-01', arrivals: 0 }])[0]).toMatchObject({
    label: '1 Nov',
    pct: 0,
  });
});
