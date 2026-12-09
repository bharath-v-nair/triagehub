import { duration, durationParts, tokenDay } from './duration';

describe('duration (one formatter for every wait and lateness, ADR 0024 §2)', () => {
  it('under 120 min: "N min"', () => {
    expect(duration(0)).toBe('0 min');
    expect(duration(37)).toBe('37 min');
    expect(duration(119)).toBe('119 min');
  });

  it('2 h to under 24 h: "2 h 05"', () => {
    expect(duration(120)).toBe('2 h 00');
    expect(duration(125)).toBe('2 h 05');
    expect(duration(23 * 60 + 59)).toBe('23 h 59');
  });

  it('24 h or more: whole days, "N d"', () => {
    expect(duration(24 * 60)).toBe('1 d');
    expect(duration(37899)).toBe('26 d');
  });

  it('never prints a negative or broken number (fail safe: 0 min)', () => {
    expect(duration(-5)).toBe('0 min');
    expect(duration(Number.NaN)).toBe('0 min');
  });

  it('splits the number from its unit for the big wait figure', () => {
    expect(durationParts(42)).toEqual({ n: '42', unit: 'min' });
    expect(durationParts(125)).toEqual({ n: '2 h 05', unit: '' });
    expect(durationParts(37931)).toEqual({ n: '26', unit: 'd' });
  });
});

describe("tokenDay (an earlier IST day's token shows its date, ADR 0024 §4)", () => {
  const now = Date.parse('2026-12-09T06:00:00Z'); // 11:30 IST, 9 Dec

  it('today (IST): no date', () => {
    expect(tokenDay('2026-12-08T19:00:00Z', now)).toBeNull(); // 00:30 IST, 9 Dec
  });

  it('an earlier IST day: "13 Nov"', () => {
    expect(tokenDay('2026-11-13T10:00:00Z', now)).toBe('13 Nov');
    expect(tokenDay('2026-12-08T18:00:00Z', now)).toBe('8 Dec'); // 23:30 IST, 8 Dec
  });

  it('no or broken arrival time: no date (nothing to show)', () => {
    expect(tokenDay('', now)).toBeNull();
    expect(tokenDay('not a date', now)).toBeNull();
  });
});
