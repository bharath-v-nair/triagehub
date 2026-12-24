import { describe, expect, it } from 'vitest';
import { noteTitle, patient, rate, sentence, trendRows, type SafetyCase } from './safety';

describe('what the records show, in one sentence', () => {
  it.each<[SafetyCase['sign'], SafetyCase['facts'], string]>([
    [
      'red_lowered',
      { given: 'yellow', rules: 'red', role: 'Nurse', reason: 'remeasured_normal' },
      'The rules said Red, the nurse gave Yellow. Reason: measured again, normal.',
    ],
    [
      'red_lowered',
      { given: 'green', rules: 'red', role: 'Doctor', reason: 'other', missing: 'reason' },
      'The rules said Red, the doctor gave Green. No reason was given.',
    ],
    [
      'no_reason',
      { given: 'green', rules: 'incomplete', role: 'Nurse', reason: 'other', missing: 'note' },
      'The rules said not enough data (at least Yellow), the nurse gave Green. Reason: other, without the note that it needs.',
    ],
    [
      'then_died',
      { given: 'yellow', minutes: 190 },
      'First zone Yellow. The patient died in the ED 3 h 10 after arrival.',
    ],
    ['green_then_red', { given: 'green', minutes: 55 }, 'First zone Green, then Red 55 min later.'],
    [
      'late_doctor',
      { given: 'red', rules: 'red', minutes: 25, target: 10, seen: true },
      'Red. A doctor came after 25 min; the target is 10 min.',
    ],
    [
      'late_doctor',
      { given: 'yellow', rules: 'yellow', minutes: 95, target: 30, seen: false },
      'Yellow. No doctor contact recorded in 95 min; the target is 30 min.',
    ],
    [
      'late_doctor',
      { given: 'yellow', rules: 'red', minutes: 25, target: 10, seen: true },
      'Yellow given, more urgent by the rules. A doctor came after 25 min; the target is 10 min.',
    ],
    [
      'late_doctor',
      { given: 'green', rules: 'red', minutes: 25, target: 10, seen: true },
      'Green given, more urgent by the rules. A doctor came after 25 min; the target is 10 min.',
    ],
    [
      'left_unseen',
      { given: 'green', rules: 'yellow', minutes: 130, target: 30, seen: false },
      'Green given, more urgent by the rules. Left after 2 h 10 without being seen; the target is 30 min.',
    ],
    ['reported', { hazard: 'H5' }, 'Reported by a reviewer: H5, re-triage not done.'],
  ])('%s', (sign, facts, text) => expect(sentence({ sign, facts })).toBe(text));
});

it('a token has the day it belongs to, also when the sign is from the next day', () =>
  expect(patient({ facts: { token: '101', day: '2026-12-08' } })).toBe('Token 101 of 8 Dec'));

it('a closed case says its finding', () => {
  expect(noteTitle({ kind: 'closed', finding: 'rule' })).toBe(
    'Closed: a triage rule needs a change',
  );
  expect(noteTitle({ kind: 'reopened', finding: null })).toBe('Opened again');
});

it('a rate needs at least 20 arrivals', () => {
  expect(rate(1, 19)).toBeNull();
  expect(rate(0, 20)).toBe(0);
  expect(rate(3, 91)).toBe(3.3);
});

it('the trend has a row for all hospitals, from the sums and not from the rates', () => {
  const rows = trendRows({
    notClosed: { red_lowered: 0, no_reason: 0, under_triage: 0, long_delay: 0, incident: 0 },
    weeks: ['2026-11-02', '2026-11-09'],
    sites: [
      { code: 'S01', arrivals: [100, 10], cases: [10, 5] },
      { code: 'S02', arrivals: [300, 40], cases: [6, 0] },
    ],
  });
  expect(rows.map((r) => [r.code, ...r.cells.map((c) => c.rate)])).toEqual([
    ['S01', 10, null],
    ['S02', 2, 0],
    ['All', 4, 10],
  ]);
  expect(rows[0].cells.map((c) => c.heat)).toEqual([100, 0]);
});
