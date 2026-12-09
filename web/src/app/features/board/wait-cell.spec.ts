import { waitNote } from './wait-cell';

type In = Parameters<typeof waitNote>[0];
const row = (zone: string | null, waitingMin: number, o: Partial<In> = {}): In => ({
  zone,
  rulesZone: null,
  waitingMin,
  seen: false,
  noSignsOfLife: false,
  ...o,
});

describe('waitNote (every timer state has words, ADR 0019 §4)', () => {
  it('says how long is left once near, how far over once late, and nothing while on time', () => {
    expect(waitNote(row('yellow', 10))).toBe('');
    expect(waitNote(row('yellow', 24))).toBe('6 min to target');
    expect(waitNote(row('yellow', 31))).toBe('1 min over target');
    expect(waitNote(row('red', 25))).toBe('critical · 15 min over target');
  });

  it('names the rules zone it measures against, and counts "no signs of life" from arrival', () => {
    expect(waitNote(row('yellow', 8, { rulesZone: 'red' }))).toBe('2 min to Red target');
    expect(waitNote(row(null, 9, { noSignsOfLife: true }))).toBe('since arrival');
  });
});

describe('waitNote: untriaged and long waits (ADR 0024)', () => {
  it('an untriaged wait is against the 10 min triage target, never "for a doctor"', () => {
    expect(waitNote(row(null, 5))).toBe('');
    expect(waitNote(row(null, 8))).toBe('2 min to triage target');
    expect(waitNote(row(null, 118))).toBe('triage overdue 108 min');
  });

  it('a very late wait reads in hours or days', () => {
    expect(waitNote(row('green', 270))).toBe('critical · 2 h 30 over target');
    expect(waitNote(row('yellow', 37931))).toBe('critical · 26 d over target');
  });
});
