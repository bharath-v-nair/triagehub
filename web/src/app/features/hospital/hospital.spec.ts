import { describe, expect, it } from 'vitest';
import {
  againstTypical,
  dispositionRows,
  headline,
  hourChart,
  metShare,
  type Now,
} from './hospital';

const zone = (zone: Now['zones'][number]['zone'], over = 0, longest: number | null = null) => ({
  zone,
  here: over,
  waiting: over,
  overTarget: over,
  longestWaitMinutes: longest,
  targetMinutes: { none: 10, red: 10, yellow: 30, green: 120 }[zone],
});
const now = (over: Partial<Now> = {}): Now => ({
  open: 0,
  zones: [zone('none'), zone('red'), zone('yellow'), zone('green')],
  red: { over: 0, overByRulesOnly: 0, longestWaitMinutes: null },
  retriageOverdue: 0,
  waitingForBed: 0,
  longestBedWaitMinutes: null,
  awaitingDeathConfirmation: 0,
  deceased: 0,
  openOver24h: 0,
  ...over,
});

describe('the headline names the most urgent thing', () => {
  it('Red over target comes before anything else', () =>
    expect(
      headline(
        now({
          zones: [zone('none', 5, 90), zone('red', 1, 134), zone('yellow'), zone('green')],
          red: { over: 1, overByRulesOnly: 0, longestWaitMinutes: 134 },
          retriageOverdue: 2,
        }),
      ),
    ).toEqual({
      tone: 'critical',
      title: '1 Red patient has waited over 10 min for a doctor',
      detail: 'Longest wait 2 h 14 · 5 others past their target · 2 re-triages overdue',
    }));
  it('no signs of life comes before a late Red, and never shows as fine', () => {
    expect(headline(now({ awaitingDeathConfirmation: 1 }))).toEqual({
      tone: 'critical',
      title: '1 patient with no signs of life: doctor now',
      detail: '',
    });
    expect(
      headline(
        now({
          awaitingDeathConfirmation: 1,
          zones: [zone('none', 1, 12), zone('red', 2, 20), zone('yellow'), zone('green')],
          red: { over: 2, overByRulesOnly: 0, longestWaitMinutes: 20 },
        }),
      ).detail,
    ).toBe('2 Red patients have waited over 10 min for a doctor · 1 other past their target');
  });
  it('a Green patient who is Red by the rules is a Red wait', () =>
    expect(
      headline(
        now({
          zones: [zone('none'), zone('red'), zone('yellow'), zone('green', 1, 15)],
          red: { over: 1, overByRulesOnly: 1, longestWaitMinutes: 15 },
        }),
      ),
    ).toEqual({
      tone: 'critical',
      title: '1 Red patient has waited over 10 min for a doctor',
      detail: 'Longest wait 15 min · 1 Red by the rules only',
    }));
  it('then any wait past its target, by group', () =>
    expect(
      headline(
        now({ zones: [zone('none', 2, 15), zone('red'), zone('yellow', 1, 40), zone('green')] }),
      ),
    ).toEqual({
      tone: 'warning',
      title: '3 patients have waited past the target',
      detail: '2 for triage · 1 Yellow',
    }));
  it('then late re-triage', () =>
    expect(headline(now({ retriageOverdue: 1 }))).toMatchObject({
      tone: 'warning',
      title: '1 re-triage overdue',
    }));
  it('a record open over 24 hours is never "all is well"', () =>
    expect(headline(now({ openOver24h: 1, waitingForBed: 3 }))).toEqual({
      tone: 'warning',
      title: '1 record open over 24 h: check if the patient is still here',
      detail: '3 patients wait for a bed',
    }));
  it('and says so when nothing is late', () =>
    expect(headline(now({ waitingForBed: 3 }))).toEqual({
      tone: 'ok',
      title: 'Nobody waits past the target',
      detail: '3 patients wait for a bed',
    }));
});

describe('against a typical day', () => {
  const a = (soFar: number, typicalSoFar: number | null) => ({
    soFar,
    typicalSoFar,
    typicalPerDay: null,
    typicalDays: null,
    hours: [],
  });
  it.each([
    [40, 36, 'About as usual by this time'],
    [60, 36, '24 more than usual by this time'],
    [20, 36, '16 fewer than usual by this time'],
    [0, 0, 'About as usual by this time'],
    [5, null, 'No typical day yet: too little history'],
  ])('%i against %j', (soFar, typical, text) =>
    expect(againstTypical(a(soFar, typical))).toBe(text),
  );
});

it('a share needs at least one finished wait', () => {
  expect(metShare({ within: 0, over: 0, waiting: 4, medianMinutes: null })).toBeNull();
  expect(metShare({ within: 2, over: 1, waiting: 0, medianMinutes: 9 })).toBe(66);
  expect(metShare({ within: 199, over: 1, waiting: 0, medianMinutes: 9 })).toBe(99);
});

it('outcomes keep an unknown kind and drop the empty ones', () =>
  expect(dispositionRows({ discharged: 4, admitted_ward: 2, new_kind: 1, absconded: 0 })).toEqual([
    { kind: 'admitted_ward', label: 'Admitted to a ward', count: 2 },
    { kind: 'discharged', label: 'Discharged', count: 4 },
    { kind: 'new_kind', label: 'new_kind', count: 1 },
  ]));

it('hours that have not come have no bar, and no history means no typical line', () => {
  const hours = [
    { hour: 0, count: 8, typical: null },
    { hour: 1, count: 0, typical: null },
    { hour: 2, count: null, typical: null },
  ];
  const chart = hourChart(hours, 30, 80);
  expect(chart.bars).toEqual([
    { hour: 0, x: 1.5, y: 0, w: 7, h: 80 },
    { hour: 1, x: 11.5, y: 80, w: 7, h: 0 },
  ]);
  expect(chart.running).toBe(1);
  expect(chart.ticks).toEqual([{ value: 5, y: 30 }]);
  expect(chart.typical).toBeNull();
  expect(
    hourChart(
      hours.map((h) => ({ ...h, typical: 4 })),
      30,
      80,
    ).typical,
  ).toBe('M0 40L10 40M10 40L20 40M20 40L30 40'.replaceAll('M10', 'L10').replaceAll('M20', 'L20'));
});
