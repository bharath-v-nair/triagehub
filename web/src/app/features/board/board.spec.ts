import { type BoardItem, attention, boardRows, inZone, sortBoard } from './board';

const T = Date.parse('2026-10-29T10:00:00Z');
const at = (min: number) => new Date(T + min * 60_000).toISOString();
// The contract's nullable zone $ref comes out of the generator as optional only.
const NONE = null as unknown as BoardItem['zone'];
let n = 0;
const item = (o: Partial<BoardItem> = {}): BoardItem => ({
  arrivalId: `a-${++n}`,
  token: String(n).padStart(3, '0'),
  displayName: 'Synthetic patient',
  sex: 'female',
  zone: 'green',
  arrivedAt: at(-30),
  waitingMinutes: 30,
  timerState: 'on_time',
  stage: 'triaged',
  version: 1,
  ...o,
});

describe('boardRows (timers on the workstation from server times)', () => {
  it('counts the wait from arrivedAt on the client, not the server minutes', () => {
    const [r] = boardRows([item({ arrivedAt: at(-42), waitingMinutes: 5 })], [], new Set(), T);
    expect(r.waitingMin).toBe(42);
  });

  it('works the re-triage timer out from the due time and never shows it less urgent than the server', () => {
    const a = item({ timerState: 'on_time' });
    const b = item({ timerState: 'critical' });
    const due = [
      { arrivalId: a.arrivalId, nextRetriageDueAt: at(-3) },
      { arrivalId: b.arrivalId, nextRetriageDueAt: at(20) },
    ];
    const rows = boardRows([a, b], due, new Set(), T);
    expect(rows.find((r) => r.arrivalId === a.arrivalId)!.timer).toBe('overdue');
    expect(rows.find((r) => r.arrivalId === b.arrivalId)!.timer).toBe('critical');
  });

  it('counts from the board item due time too, so a row due later keeps counting offline', () => {
    const [r] = boardRows([item({ nextRetriageDueAt: at(-2) })], [], new Set(), T);
    expect(r).toMatchObject({ dueAt: at(-2), timer: 'overdue' });
  });

  it('carries the arrival status ("no signs of life" flag), waiting when absent', () => {
    expect(boardRows([item({ status: 'awaiting_death_confirmation' })], [], new Set(), T)[0].status).toBe(
      'awaiting_death_confirmation',
    );
    expect(boardRows([item()], [], new Set(), T)[0].status).toBe('waiting');
  });

  it('treats a missing or unknown server timer state as critical', () => {
    const [r] = boardRows([item({ timerState: undefined })], [], new Set(), T);
    expect(r.timer).toBe('critical');
    const [s] = boardRows(
      [item({ timerState: 'later' as BoardItem['timerState'] })],
      [],
      new Set(),
      T,
    );
    expect(s.timer).toBe('critical');
  });

  it('marks arrivals with a triage alert from the feed', () => {
    const a = item();
    const [r] = boardRows([a], [], new Set([a.arrivalId!]), T);
    expect(r.alert).toBe(true);
  });
});

describe('sortBoard', () => {
  it('puts not triaged first, then Red, Yellow, Green, longest wait first; an unknown zone counts as not triaged', () => {
    const rows = boardRows(
      [
        item({ token: 'G1', zone: 'green', arrivedAt: at(-50) }),
        item({ token: 'Y1', zone: 'yellow', arrivedAt: at(-10) }),
        item({ token: 'R1', zone: 'red', arrivedAt: at(-5) }),
        item({ token: 'R2', zone: 'red', arrivedAt: at(-20) }),
        item({ token: 'N1', zone: NONE }),
        item({ token: 'X1', zone: 'purple' as BoardItem['zone'] }),
      ],
      [],
      new Set(),
      T,
    );
    expect(sortBoard(rows).map((r) => r.token)).toEqual(['N1', 'X1', 'R2', 'R1', 'Y1', 'G1']);
  });
});

describe('attention (pinned above the board, never filtered)', () => {
  it('holds Red not yet seen, overdue or critical re-triage, alerts and unknown zones', () => {
    const rows = boardRows(
      [
        item({ token: 'R-new', zone: 'red', stage: 'triaged' }),
        item({ token: 'R-seen', zone: 'red', stage: 'seen' }),
        item({ token: 'G-late', zone: 'green', timerState: 'overdue' }),
        item({ token: 'G-ok', zone: 'green' }),
        item({ token: 'X', zone: 'blue' as BoardItem['zone'] }),
      ],
      [],
      new Set(),
      T,
    );
    expect(attention(rows).map((r) => r.token)).toEqual(['X', 'R-new', 'G-late']);
  });
});

describe('inZone ("my zone" filter)', () => {
  it('keeps the chosen zone only; "all" keeps everyone', () => {
    const rows = boardRows(
      [item({ zone: 'red' }), item({ zone: 'green' }), item({ zone: NONE })],
      [],
      new Set(),
      T,
    );
    expect(inZone(rows, 'green').map((r) => r.zone)).toEqual(['green']);
    expect(inZone(rows, 'none').map((r) => r.zone)).toEqual([null]);
    expect(inZone(rows, 'all')).toHaveLength(3);
  });
});
