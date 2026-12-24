import { expect, it } from 'vitest';
import { by, changeText, readings, remarks, steps, title, type Event } from './timeline';

const event = (
  kind: Event['kind'],
  facts: Event['facts'] = {},
  at = '2026-12-08T05:30:00Z',
  receivedAt = at,
): Event => ({ at, receivedAt, kind, role: 'Nurse', person: null, facts });

it('a triage says where the person and the rules differ, and nothing when they agree', () => {
  const same = { zone: 'green', rules: 'green', server: 'green', offline: false, flags: [] };
  expect(remarks(event('triaged', same))).toEqual([]);
  expect(
    remarks(event('triaged', { ...same, rules: 'yellow', server: 'red', reason: 'wrong_reading' })),
  ).toEqual(['The rules said Yellow. Reason: wrong reading.', "The server's rules said Red."]);
  // Raising a zone needs no reason (ADR 0023), so none is missing.
  expect(remarks(event('triaged', { ...same, zone: 'red' }))).toEqual(['The rules said Green.']);
  expect(remarks(event('triaged', { ...same, rules: 'red', server: 'red', reason: null }))).toEqual(
    ['The rules said Red. No reason was given.'],
  );
});

it('a late record says how late, and whether it was written offline', () => {
  const late = event('retriaged', { zone: 'red', rules: 'red', server: 'red', offline: true });
  late.receivedAt = '2026-12-08T06:12:00Z';
  expect(remarks(late)).toEqual(['Written without a connection. The server got it 42 min later.']);
  late.receivedAt = '2026-12-08T05:33:00Z';
  expect(remarks(late)).toEqual([]);
});

it('says the time between two events only when somebody waited', () => {
  const list = steps([
    event('arrived'),
    event('triaged', {}, '2026-12-08T05:36:00Z'),
    event('doctor_seen', {}, '2026-12-08T08:41:00Z'),
  ]);
  expect(list.map((e) => e.gap)).toEqual([null, null, '3 h 05']);
});

it('says the date when midnight in India has passed', () => {
  const list = steps([
    event('arrived', {}, '2026-12-08T18:20:00Z'),
    event('triaged', {}, '2026-12-08T18:35:00Z'),
    event('doctor_seen', {}, '2026-12-08T18:50:00Z'),
  ]);
  expect(list.map((e) => e.day)).toEqual([null, 'Wed 9 Dec', null]);
});

it('a re-triage says first which readings changed, and what they were', () => {
  const first = event('triaged', { inputs: { pulse: 96, spo2: 95 } });
  const again = event('retriaged', { inputs: { pulse: 96, spo2: 88 } });
  const [, step] = steps([first, again]);
  expect(readings(step, step.before).map((f) => [f.key, f.value, f.was])).toEqual([
    ['spo2', '88', '95'],
    ['pulse', '96', null],
  ]);
  expect(readings(first).every((f) => f.was === null)).toBe(true);
});

it('says the unit of a reading, once', () => {
  const inputs = { heartRate: 96, systolicBp: 104, spo2: 95, temperatureC: 37, gestationWeeks: 34 };
  expect(
    readings(event('triaged', { inputs })).map((f) => [f.label, f.value, f.unit].join('|')),
  ).toEqual([
    'Pulse|96|/min',
    'SBP|104|mmHg',
    'SpO₂ %|95|',
    'Temperature|37 °C|',
    'Gestation|34|weeks',
  ]);
});

it('titles and people in words', () => {
  expect(title(event('decided', { outcome: 'admitted_icu' }))).toMatch(
    /^Doctor's decision: Admitted/,
  );
  expect(title(event('left', { how: 'lwbs' }))).toBe('Closed: left without being seen');
  expect(title(event('treated', { amended: true }))).toBe('Treatment recorded, corrected');
  expect(by({ role: 'Nurse', person: 'Asha R' })).toBe('Asha R, nurse');
  expect(by({ role: 'DEO', person: null })).toBe('registration desk');
  expect(
    changeText({
      at: '',
      role: null,
      person: null,
      action: 'update',
      entity: 'triage.arrival_state',
      fields: [],
      intact: true,
    }),
  ).toBe('Board: changed');
});

it('a missing reason is not read as the reason "other"', () => {
  const lowered = { zone: 'green', rules: 'yellow', server: 'yellow', reason: 'other' };
  expect(remarks(event('triaged', { ...lowered, missing: 'reason' }))).toEqual([
    'The rules said Yellow. No reason was given.',
  ]);
  expect(remarks(event('triaged', { ...lowered, missing: 'note' }))).toEqual([
    'The rules said Yellow. Reason: other, without the note that it needs.',
  ]);
});

it('names the doctor when a nurse entered the contact, and how a conflict ended', () => {
  const seen = {
    ...event('doctor_seen', { applied: true, doctor: 'Dr Anil K' }),
    person: 'Asha R',
  };
  expect(remarks(seen)).toEqual(['Doctor: Dr Anil K.']);
  expect(remarks({ ...seen, person: 'Dr Anil K' })).toEqual([]);
  expect(title(event('conflict_resolved', { conflict: 'stub_merge', outcome: 'linked' }))).toBe(
    'A person linked that triage to this visit',
  );
  expect(title(event('conflict_resolved', { outcome: 'visit_ended' }))).toBe(
    'Closed, because the visit ended',
  );
});
