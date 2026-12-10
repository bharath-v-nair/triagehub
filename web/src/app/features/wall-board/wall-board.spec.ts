import {
  type WallBoardItem,
  fitWall,
  moreNote,
  needGroups,
  rowBudget,
  tileStatus,
  wallLayout,
  wallNeeds,
  wallRows,
  stuckLine,
  deceasedWallLine,
  wallSplit,
} from './wall-board';
import { rowStatus } from '../board/board';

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

  it('a decided patient keeps its tile with the quiet decision pill (ADR 0025 §7)', () => {
    const [bed, other, unknown] = wallRows(
      [
        item({ status: 'decided', stage: 'decided', decision: 'admitted', decidedAt: at(-130) }),
        item({ status: 'decided', stage: 'decided', decision: 'other', decidedAt: at(-25) }),
        item({ status: 'decided', stage: 'decided', decision: null }),
      ],
      T,
    );
    expect(tileStatus(bed!, T)?.parts).toEqual([
      { tone: 'note', icon: 'bed', short: 'Waiting for bed 2 h 10' },
    ]);
    expect(tileStatus(other!, T)?.parts).toMatchObject([{ short: 'Decided · not left 25 min' }]);
    expect(tileStatus(unknown!, T)?.parts).toMatchObject([{ short: 'Decided · not left' }]);
  });

  it('no signs of life is its own state', () => {
    const [r] = wallRows([item({ zone: null, status: 'awaiting_death_confirmation' })], T);
    expect(r.noSignsOfLife).toBe(true);
  });
});

describe('tileStatus (the doctor board chip items, never calmer than the board)', () => {
  const row = (o: Partial<WallBoardItem>) => wallRows([item(o)], T)[0];
  const one = (o: Partial<WallBoardItem>) => tileStatus(row(o), T);
  const words = (o: Partial<WallBoardItem>) => one(o)?.parts.map((p) => `${p.tone}:${p.short}`);

  it('uses the board chip items word for word, in the same order and tones', () => {
    for (const o of [
      { zone: 'red', arrivedAt: at(-2) },
      { zone: 'red', arrivedAt: at(-14) },
      { zone: 'yellow', timerState: 'overdue', nextRetriageDueAt: at(-8) },
      { zone: 'yellow', arrivedAt: at(-45) },
      { zone: 'yellow', timerState: 'due_soon', nextRetriageDueAt: at(4) },
      { zone: 'green', rulesZone: 'yellow', alert: true },
    ] as Partial<WallBoardItem>[]) {
      const board = rowStatus(row(o), T).slice(0, 2);
      expect(one(o)?.parts).toEqual(board.map(({ tone, icon, short }) => ({ tone, icon, short })));
    }
  });

  it('Red not seen, a late wait, a late or due re-triage', () => {
    expect(words({ zone: 'red', arrivedAt: at(-2) })).toEqual(['critical:Not seen']);
    expect(
      words({
        zone: 'yellow',
        arrivedAt: at(-10),
        timerState: 'overdue',
        nextRetriageDueAt: at(-8),
      }),
    ).toEqual(['late:Re-triage 8 min late']);
    expect(
      words({
        zone: 'yellow',
        arrivedAt: at(-10),
        timerState: 'due_soon',
        nextRetriageDueAt: at(4),
      }),
    ).toEqual(['soon:Re-triage in 4 min']);
  });

  it('fails safe: the most urgent tone leads (a wait far over target beats a plain late re-triage)', () => {
    expect(
      words({
        zone: 'yellow',
        arrivedAt: at(-75),
        timerState: 'overdue',
        nextRetriageDueAt: at(-8),
      }),
    ).toEqual(['critical:45 min over', 'late:Re-triage 8 min late']);
  });

  it('fails safe: rules more urgent, an alert, and no signs of life always say so, seen or not', () => {
    expect(words({ zone: 'green', rulesZone: 'yellow', alert: true })?.[0]).toBe(
      'critical:Rules: Yellow',
    );
    expect(
      words({
        zone: 'green',
        rulesZone: 'red',
        alert: true,
        stage: 'seen',
        withDoctor: 'Dr Anil K',
      })?.[0],
    ).toBe('critical:Rules: Red');
    expect(words({ zone: 'green', alert: true })?.[0]).toBe('late:Check triage');
    expect(
      words({ zone: null, stage: 'registered', status: 'awaiting_death_confirmation' }),
    ).toEqual(['critical:No signs of life']);
  });

  it('a past due time never reads "in N min"', () => {
    expect(
      words({ zone: 'yellow', timerState: 'due_soon', nextRetriageDueAt: at(-3) })?.[0],
    ).toMatch(/late|overdue/);
  });

  it('"With" the doctor under the pills, alone and quiet when nothing needs action; nothing for an on-time wait', () => {
    expect(one({ zone: 'yellow', withDoctor: 'Dr Anil K', stage: 'seen' })).toEqual({
      parts: [],
      with: 'With Dr Anil K',
      open: null,
    });
    expect(one({ zone: 'yellow', stage: 'seen' })?.with).toBe('With doctor');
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

describe('needGroups (one marker per kind, every token beside it)', () => {
  it('groups by kind in the list order, rules per rules zone, keeping each token once', () => {
    const rows = wallRows(
      [
        item({ token: '052', zone: 'red', arrivedAt: at(-14) }),
        item({ token: '058', zone: 'green', rulesZone: 'red', alert: true }),
        item({ token: '061', zone: 'red', arrivedAt: at(-3) }),
        item({ token: '070', zone: 'green', rulesZone: 'yellow', alert: true }),
      ],
      T,
    );
    expect(needGroups(wallNeeds(rows))).toEqual([
      { kind: 'rules', rulesZone: 'red', tokens: [{ token: '058', day: null }] },
      { kind: 'rules', rulesZone: 'yellow', tokens: [{ token: '070', day: null }] },
      {
        kind: 'red',
        rulesZone: null,
        tokens: [
          { token: '052', day: null },
          { token: '061', day: null },
        ],
      },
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

  it('when action tiles alone overflow, the least urgent go behind "+N more" too, so nothing falls off the screen (D1)', () => {
    const rows = wallRows(
      Array.from({ length: 30 }, (_, i) =>
        item({ zone: 'green', arrivedAt: at(-200 - i), nextRetriageDueAt: at(-60 - i) }),
      ),
      T,
    );
    const { shown, hidden } = fitWall(rows, 10);
    expect(shown).toHaveLength(9);
    expect(hidden).toHaveLength(21);
    expect(shown).toEqual(rows.slice(0, 9));
  });
});

describe('fitWall keeps the most urgent when action tiles alone overflow (review of D1)', () => {
  it('a critical tile that sorts last on the board stays on the wall; softer tiles go behind "+N more"', () => {
    const soft = Array.from({ length: 6 }, () =>
      item({
        zone: 'green',
        arrivedAt: at(-100),
        nextRetriageDueAt: at(3),
        timerState: 'due_soon',
      }),
    );
    const critical = item({
      zone: 'green',
      arrivedAt: at(-2),
      nextRetriageDueAt: at(-90),
      timerState: 'critical',
      stage: 'seen',
    });
    const rows = wallRows([...soft, critical], T);
    expect(rows.at(-1)!.token).toBe(critical.token);
    const { shown, hidden } = fitWall(rows, 4);
    expect(shown.map((r) => r.token)).toContain(critical.token);
    expect(shown).toHaveLength(3);
    expect(hidden).toHaveLength(4);
    // Shown tiles keep the board's own order.
    expect(shown.map((r) => r.token)).toEqual(
      rows.filter((r) => shown.includes(r)).map((r) => r.token),
    );
  });

  it('"+N more" says how many hidden are critical', () => {
    const rows = wallRows(
      [
        item({ arrivedAt: at(-90), nextRetriageDueAt: at(-30), timerState: 'critical' }),
        item({ arrivedAt: at(-90), nextRetriageDueAt: at(-2) }),
      ],
      T,
    );
    expect(moreNote(rows).text).toBe('more · 2 need action · 1 critical');
  });
});

describe('moreNote (the "+N more" tile says exactly how many of the hidden need action)', () => {
  it('says "none late" only when every hidden tile is quiet', () => {
    const quiet = wallRows([item({ arrivedAt: at(-5) })], T);
    expect(moreNote(quiet)).toEqual({ text: 'more · none late', action: 0 });
  });

  it('counts the hidden tiles that need action', () => {
    const rows = wallRows(
      [
        item({ arrivedAt: at(-5) }),
        item({ arrivedAt: at(-90), nextRetriageDueAt: at(-3) }),
        item({ arrivedAt: at(-90), nextRetriageDueAt: at(-2) }),
      ],
      T,
    );
    expect(moreNote(rows)).toEqual({ text: 'more · 2 need action', action: 2 });
    expect(moreNote(rows.slice(1, 2))).toEqual({ text: 'more · 1 needs action', action: 1 });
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

  it('then cuts rows that hold action tiles, down to one row per group, so the wall never runs off the screen (D1)', () => {
    expect(rowBudget([g('red', 1), g('yellow', 2, 2), g('green', 6, 6)], 4)).toEqual([1, 1, 2]);
    expect(rowBudget([g('red', 1), g('yellow', 2, 2), g('green', 6, 6)], 2)).toEqual([1, 1, 1]);
  });
});

describe('the wall with arrivals open over 24 h (ADR 0024)', () => {
  const DAY = 24 * 60;

  it('sets aside non-Red arrivals open over 24 h: off the tiles, the count and "Needs doctor now", one line instead', () => {
    const rows = wallRows(
      [
        item({ token: '101', zone: 'yellow', arrivedAt: at(-26 * DAY) }),
        item({
          token: '102',
          zone: 'green',
          alert: true,
          rulesZone: 'yellow',
          arrivedAt: at(-3 * DAY),
        }),
        item({ token: '103', zone: 'red', arrivedAt: at(-26 * DAY) }),
        item({ token: '104', zone: 'green', arrivedAt: at(-20) }),
      ],
      T,
    );
    const w = wallSplit(rows);
    expect(w.current.map((r) => r.token)).toEqual(['103', '104']);
    expect(w.stuck).toBe(2);
    expect(stuckLine(w.stuck)).toBe(
      '2 more open over 24 h, not counted · nurse in charge: check who has left',
    );
    expect(stuckLine(1)).toBe(
      '1 more open over 24 h, not counted · nurse in charge: check who has left',
    );
    expect(wallNeeds(w.current).flatMap((n) => n.row.token)).toEqual(['103']);
  });

  it('a Red open over 24 h stays a tile, labelled "open 26 d · check"', () => {
    const [red] = wallRows([item({ zone: 'red', arrivedAt: at(-26 * DAY - 5) })], T);
    expect(tileStatus(red!, T)?.open).toBe('open 26 d · check');
    const [fresh] = wallRows([item({ zone: 'red', arrivedAt: at(-5) })], T);
    expect(tileStatus(fresh!, T)?.open ?? null).toBeNull();
  });

  it('an earlier day\'s token shows its date in "Needs doctor now" too', () => {
    const rows = wallRows(
      [item({ token: '101', zone: 'red', arrivedAt: '2026-11-08T10:00:00Z' })],
      T,
    );
    expect(needGroups(wallNeeds(rows))[0]!.tokens).toEqual([{ token: '101', day: '8 Nov' }]);
  });

  it("a tile's late wait and re-triage read in days, never 37899 min", () => {
    const [r] = wallRows(
      [
        item({
          zone: 'red',
          arrivedAt: at(-37931),
          timerState: 'overdue',
          nextRetriageDueAt: at(-37899),
        }),
      ],
      T,
    );
    const shorts = tileStatus(r!, T)!.parts.map((p) => p.short);
    expect(shorts.join(' ')).not.toMatch(/\d{4,}/);
    expect(shorts).toContain('26 d over');
  });

  it('an untriaged patient over 10 min is a violet "Triage overdue" tile, never behind "+N more"', () => {
    const rows = wallRows(
      [
        item({ token: '118', zone: null, stage: 'registered', arrivedAt: at(-118) }),
        ...Array.from({ length: 6 }, () =>
          item({ zone: null, stage: 'registered', arrivedAt: at(-2) }),
        ),
      ],
      T,
    );
    const late = rows.find((r) => r.token === '118')!;
    expect(tileStatus(late, T)!.parts[0]).toMatchObject({
      tone: 'critical',
      short: 'Triage overdue 108 min',
    });
    expect(fitWall(rows, 3).shown).toContain(late);
  });
});

describe('a recorded death on the wall (ADR 0027 §8)', () => {
  it('is no tile and not "in department": one line counts the bodies still in the ED', () => {
    const rows = wallRows(
      [
        item({ token: '401', zone: 'red' }),
        item({
          token: '402',
          zone: 'black',
          status: 'decided',
          stage: 'decided',
          decision: 'other',
          decidedAt: at(-5),
        }),
      ],
      T,
    );
    const w = wallSplit(rows);
    expect(w.current.map((r) => r.token)).toEqual(['401']);
    expect(w.deceased).toBe(1);
    expect(deceasedWallLine(1)).toBe('1 deceased · body in the ED · not counted above');
    expect(deceasedWallLine(2)).toBe('2 deceased · bodies in the ED · not counted above');
  });

  it('fail safe: the desk flag "no signs of life" stays in "Needs doctor now", never in the count', () => {
    const rows = wallRows(
      [item({ zone: null, status: 'awaiting_death_confirmation', stage: 'registered' })],
      T,
    );
    const w = wallSplit(rows);
    expect(w.deceased).toBe(0);
    expect(wallNeeds(w.current).map((n) => n.kind)).toEqual(['no_signs_of_life']);
  });
});
