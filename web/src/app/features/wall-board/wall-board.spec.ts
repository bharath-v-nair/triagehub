import {
  type WallBoardItem,
  fitWall,
  rowBudget,
  tileStatus,
  wallLayout,
  wallNeeds,
  wallRows,
} from './wall-board';

const T = Date.parse('2026-11-09T10:00:00Z');
const at = (min: number) => new Date(T + min * 60_000).toISOString();
let n = 0;
const item = (o: Partial<WallBoardItem> = {}): WallBoardItem => ({
  token: String(++n).padStart(3, '0'),
  zone: 'green',
  arrivedAt: at(-30),
  waitingMinutes: 30,
  timerState: 'on_time',
  nextRetriageDueAt: null,
  stage: 'triaged',
  status: 'waiting',
  withDoctor: null,
  rulesZone: null,
  alert: false,
  ...o,
});

describe('wallRows (the display-safe projection, read with the board functions)', () => {
  it('carries no patient field: name, age, sex and complaint stay empty', () => {
    const [r] = wallRows([item()], T);
    expect(r.name).toBe('');
    expect(r.ageYears).toBeNull();
    expect(r.sex).toBe('');
    expect(r.complaint).toBeNull();
  });

  it('counts the wait from arrivedAt on the TV, keys each row by token and arrival time', () => {
    const [a, b] = wallRows(
      [item({ token: '007', arrivedAt: at(-42) }), item({ token: '007', arrivedAt: at(-3) })],
      T,
    );
    expect(a.waitingMin).toBe(42);
    expect(a.arrivalId).not.toBe(b.arrivalId);
  });

  it('a "With" doctor or a seen stage stops the wait; "With" keeps the name', () => {
    const [withDr, seen, waiting] = wallRows(
      [item({ withDoctor: 'Dr Priya V' }), item({ stage: 'seen' }), item()],
      T,
    );
    expect(withDr.seen).toBe(true);
    expect(withDr.withDoctor).toBe('Dr Priya V');
    expect(seen.seen).toBe(true);
    expect(waiting.seen).toBe(false);
  });

  it('fails safe: rules more urgent than the zone given are kept; a less urgent rules zone is ignored', () => {
    const [up, down] = wallRows(
      [item({ zone: 'green', rulesZone: 'red' }), item({ zone: 'red', rulesZone: 'green' })],
      T,
    );
    expect(up.rulesZone).toBe('red');
    expect(down.rulesZone).toBeNull();
  });

  it('never shows a timer less urgent than the server; an unknown state is critical', () => {
    const [server, unknown] = wallRows(
      [
        item({ timerState: 'overdue', nextRetriageDueAt: at(30) }),
        item({ timerState: 'later' as WallBoardItem['timerState'] }),
      ],
      T,
    );
    expect(server.timer).toBe('overdue');
    expect(unknown.timer).toBe('critical');
  });

  it('fails safe: a row with no arrival time is flagged, never shown as fresh and on time', () => {
    const [r] = wallRows([item({ arrivedAt: null, waitingMinutes: 0 })], T);
    expect(r.timer).toBe('critical');
  });

  it('any triage alert is flagged, so it is never hidden behind "+N more"', () => {
    const [r] = wallRows([item({ alert: true })], T);
    expect(r.alert).toBe(true);
    expect(wallNeeds([r]).map((x) => x.kind)).toEqual(['alert']);
  });

  it('no signs of life is its own state', () => {
    const [r] = wallRows([item({ zone: null, status: 'awaiting_death_confirmation' })], T);
    expect(r.noSignsOfLife).toBe(true);
  });
});

describe('tileStatus (one short line per tile, most urgent first)', () => {
  const one = (o: Partial<WallBoardItem>) => tileStatus(wallRows([item(o)], T)[0], T);

  it('Red not seen comes first, with how far over the Red target', () => {
    expect(one({ zone: 'red', arrivedAt: at(-2) })).toEqual({ text: 'Red not seen', hot: true });
    expect(one({ zone: 'red', arrivedAt: at(-14) })?.text).toBe('Red not seen · 4 min over');
  });

  it('a lower zone the rules say is Red reads as the rules, never as a Red patient', () => {
    expect(one({ zone: 'green', rulesZone: 'red' })).toEqual({
      text: 'not seen',
      hot: true,
      rules: 'red',
    });
  });

  it('a late re-triage, then a late wait, then a re-triage due soon', () => {
    expect(one({ zone: 'yellow', timerState: 'overdue', nextRetriageDueAt: at(-8) })).toEqual({
      text: 're-triage late 8 min',
      hot: true,
    });
    expect(one({ zone: null, timerState: 'critical', nextRetriageDueAt: at(-12) })?.text).toBe(
      'triage late 12 min',
    );
    expect(one({ zone: 'yellow', arrivedAt: at(-45) })).toEqual({
      text: '15 min over target',
      hot: true,
    });
    expect(one({ zone: 'yellow', timerState: 'due_soon', nextRetriageDueAt: at(4) })?.text).toBe(
      're-triage in 4 min',
    );
  });

  it('a wait near its target says so in words, not only with the bar (ADR 0019 §4)', () => {
    expect(one({ zone: 'yellow', arrivedAt: at(-25) })).toEqual({
      text: '5 min to target',
      hot: true,
    });
  });

  it('with a doctor: "With" and the name, quiet; nothing for an on-time wait', () => {
    expect(one({ zone: 'yellow', withDoctor: 'Dr Anil K' })).toEqual({
      text: 'With Dr Anil K',
      hot: false,
    });
    expect(one({ zone: 'yellow', stage: 'seen' })?.text).toBe('With doctor');
    expect(one({ zone: 'green', arrivedAt: at(-5) })).toBeNull();
  });
});

describe('wallNeeds ("Needs doctor now" on the TV)', () => {
  it('no signs of life, then rules more urgent, then Red not seen by longest wait; each once', () => {
    const rows = wallRows(
      [
        item({ token: 'R1', zone: 'red', arrivedAt: at(-3) }),
        item({ token: 'R2', zone: 'red', arrivedAt: at(-9) }),
        item({ token: 'M', zone: 'green', rulesZone: 'red' }),
        item({ token: 'D', zone: null, status: 'awaiting_death_confirmation' }),
        item({ token: 'S', zone: 'red', withDoctor: 'Dr X' }),
      ],
      T,
    );
    expect(wallNeeds(rows).map((x) => [x.row.token, x.kind])).toEqual([
      ['D', 'no_signs_of_life'],
      ['M', 'rules'],
      ['R2', 'red'],
      ['R1', 'red'],
    ]);
  });
});

describe('wallLayout and fitWall (a TV cannot scroll; nobody who needs action is hidden)', () => {
  it('more tiles per row as the department fills', () => {
    expect(wallLayout(20)).toEqual({ cols: 5, density: 'normal' });
    expect(wallLayout(40)).toEqual({ cols: 6, density: 'compact' });
    expect(wallLayout(70)).toEqual({ cols: 7, density: 'dense' });
  });

  it('hides quiet tiles past the cap behind "+N more", never one that needs action', () => {
    const rows = wallRows(
      [
        ...Array.from({ length: 30 }, () => item({ zone: 'green', arrivedAt: at(-5) })),
        item({ zone: 'green', arrivedAt: at(-300) }),
      ],
      T,
    );
    const { shown, hidden } = fitWall(rows, 21);
    expect(shown.length + hidden.length).toBe(31);
    expect(shown.length).toBeLessThanOrEqual(21);
    expect(shown.some((r) => r.waitingMin === 300)).toBe(true);
  });

  it('keeps every tile when they fit', () => {
    const rows = wallRows([item(), item()], T);
    expect(fitWall(rows, 21).hidden).toEqual([]);
  });
});

describe('rowBudget (fill the screen before anything goes behind "+N more")', () => {
  const g = (zone: string, rows: number, keep = 1) => ({ zone, rows, keep });

  it('gives every group all its rows when they fit', () => {
    expect(rowBudget([g('red', 1), g('yellow', 3), g('green', 4)], 8)).toEqual([1, 3, 4]);
  });

  it('takes rows from the biggest quiet group first, never below what must stay, never from Red', () => {
    expect(rowBudget([g('red', 3), g('yellow', 3), g('green', 6)], 9)).toEqual([3, 3, 3]);
    expect(rowBudget([g('red', 3), g('yellow', 4), g('green', 4, 3)], 8)).toEqual([3, 2, 3]);
    expect(rowBudget([g('red', 3), g('green', 2)], 1)).toEqual([3, 1]);
  });
});
