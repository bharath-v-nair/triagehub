import { dueAfter, timerState } from './retriage';

const T = Date.parse('2026-10-29T10:00:00Z');
const at = (min: number) => new Date(T + min * 60_000).toISOString();

describe('timerState (LLD §4.3, review S12: the same rule as the server)', () => {
  it('is on time until 5 min before, due soon, overdue from the due time, critical 15 min after', () => {
    expect(timerState(at(10), T)).toBe('on_time');
    expect(timerState(at(5), T + 1)).toBe('due_soon');
    expect(timerState(at(5), T)).toBe('due_soon');
    expect(timerState(at(0), T)).toBe('overdue');
    expect(timerState(at(-14), T)).toBe('overdue');
    expect(timerState(at(-15), T)).toBe('critical');
  });

  it('treats a missing or unreadable due time as critical, never on time', () => {
    expect(timerState(null, T)).toBe('critical');
    expect(timerState(undefined, T)).toBe('critical');
    expect(timerState('not a date', T)).toBe('critical');
  });
});

describe('dueAfter (re-triage interval from the rule version)', () => {
  const minutes = { red: 15, yellow: 30, green: 60 };
  it('uses the shortest interval of the zones given', () => {
    expect(dueAfter(at(0), ['green'], minutes)).toBe(at(60));
    expect(dueAfter(at(0), ['green', 'yellow'], minutes)).toBe(at(30));
  });
  it('uses the shortest of all zones for an incomplete or unknown zone, and 15 min with no version', () => {
    expect(dueAfter(at(0), ['incomplete'], minutes)).toBe(at(15));
    expect(dueAfter(at(0), ['green'], undefined)).toBe(at(15));
    expect(dueAfter(at(0), ['green'], { green: 60 })).toBe(at(15));
  });
});
