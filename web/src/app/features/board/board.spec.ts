import {
  type BoardItem,
  type BoardRow,
  boardRows,
  fitColumn,
  hasAlert,
  inGroup,
  needs,
  nurseLoweredRed,
  actNow,
  retriageNote,
  rowStatus,
  shortDoctor,
  waitState,
  triagedByChip,
  zoneGroups,
  STUCK_AFTER_MIN,
  TRIAGE_TARGET_MIN,
  openLong,
  splitStuck,
  deceasedLine,
  mlcBadge,
  stuck,
  canMarkLeft,
  tokenText,
} from './board';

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
    expect(
      boardRows([item({ status: 'awaiting_death_confirmation' })], [], new Set(), T)[0].status,
    ).toBe('awaiting_death_confirmation');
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

interface AlertInfo {
  reasons: string[];
  serverZone?: string | null;
}
const rowsOf = (items: BoardItem[], alerts = new Map<string, AlertInfo>()) =>
  boardRows(items, [], alerts, T);

describe('boardRows: "With" and the rules zone', () => {
  it('takes the doctor from responsibleDoctorId and counts a seen stage or treatment as seen', () => {
    const rows = rowsOf([
      item({ responsibleDoctorId: 'dr-1' }),
      item({ stage: 'seen' }),
      item({ status: 'in_treatment' }),
      // A decided patient still in the ED (ADR 0025): a doctor has decided, so the doctor wait has stopped.
      item({ status: 'decided', stage: 'decided' }),
      item(),
    ]);
    expect(rows.map((r) => [r.doctorId, r.seen])).toEqual([
      ['dr-1', true],
      [null, true],
      [null, true],
      [null, true],
      [null, false],
    ]);
  });

  it('keeps the rules zone only when the alert says the rules are more urgent than the zone given', () => {
    const up = item({ zone: 'yellow' });
    const down = item({ zone: 'red' });
    const stale = item({ zone: 'green' });
    const rows = rowsOf(
      [up, down, stale],
      new Map([
        [up.arrivalId!, { reasons: ['more_urgent'], serverZone: 'red' }],
        [down.arrivalId!, { reasons: ['mismatch'], serverZone: 'green' }],
        [stale.arrivalId!, { reasons: ['stale_rule_version'], serverZone: null }],
      ]),
    );
    expect(rows.map((r) => [r.rulesZone, r.alert, r.alertReasons])).toEqual([
      ['red', true, ['more_urgent']],
      [null, true, ['mismatch']],
      [null, true, ['stale_rule_version']],
    ]);
  });
});

describe('waitState (wait for a doctor against the zone target, ADR 0019 §2)', () => {
  const wait = (o: Partial<BoardItem>, alert?: AlertInfo) => {
    const i = item(o);
    return waitState(rowsOf([i], alert ? new Map([[i.arrivalId!, alert]]) : undefined)[0]);
  };

  it('is near from 75% of the target, over past it and critical past twice it', () => {
    expect(wait({ zone: 'yellow', arrivedAt: at(-22) }).level).toBe('ok');
    expect(wait({ zone: 'yellow', arrivedAt: at(-23) }).level).toBe('due');
    expect(wait({ zone: 'yellow', arrivedAt: at(-31) })).toMatchObject({
      level: 'over',
      over: 1,
      target: 30,
    });
    expect(wait({ zone: 'red', arrivedAt: at(-21) })).toMatchObject({
      level: 'critical',
      over: 11,
    });
    expect(wait({ zone: 'green', arrivedAt: at(-60) })).toMatchObject({ level: 'ok', ratio: 0.5 });
  });

  it('measures against the rules zone when the rules say more urgent (fail safe)', () => {
    expect(
      wait({ zone: 'yellow', arrivedAt: at(-13) }, { reasons: ['more_urgent'], serverZone: 'red' }),
    ).toMatchObject({ level: 'over', target: 10, over: 3, against: 'red' });
  });

  it('has no target for an unknown zone, the triage target before triage (ADR 0024 §3), and is critical for no signs of life', () => {
    expect(wait({ zone: NONE })).toMatchObject({ target: 10, triage: true });
    expect(wait({ zone: 'purple' as BoardItem['zone'] }).level).toBe('none');
    expect(wait({ zone: NONE, status: 'awaiting_death_confirmation' }).level).toBe('critical');
  });

  it('stops once a doctor has the patient', () => {
    expect(wait({ zone: 'red', arrivedAt: at(-90), responsibleDoctorId: 'dr-1' }).level).toBe(
      'seen',
    );
  });
});

describe('zoneGroups (one table grouped by zone; the columns view uses the same)', () => {
  it('has Not triaged, Red, Yellow, Green in that order; an unknown zone goes with Not triaged, never Green', () => {
    const gs = zoneGroups(
      rowsOf([
        item({ token: 'G1', zone: 'green' }),
        item({ token: 'X1', zone: 'purple' as BoardItem['zone'], arrivedAt: at(-40) }),
        item({ token: 'N1', zone: NONE }),
      ]),
    );
    expect(gs.map((g) => [g.zone, g.rows.map((r) => r.token)])).toEqual([
      ['none', ['X1', 'N1']],
      ['red', []],
      ['yellow', []],
      ['green', ['G1']],
    ]);
  });

  it('sorts rules-more-urgent first, then not seen by longest wait, then seen', () => {
    const up = item({ token: 'UP', zone: 'yellow', arrivedAt: at(-1) });
    const g = zoneGroups(
      rowsOf(
        [
          item({ token: 'SEEN', zone: 'yellow', arrivedAt: at(-80), stage: 'seen' }),
          item({ token: 'W10', zone: 'yellow', arrivedAt: at(-10) }),
          item({ token: 'W20', zone: 'yellow', arrivedAt: at(-20) }),
          up,
        ],
        new Map([[up.arrivalId!, { reasons: ['more_urgent'], serverZone: 'red' }]]),
      ),
    ).find((x) => x.zone === 'yellow')!;
    expect(g.rows.map((r) => r.token)).toEqual(['UP', 'W20', 'W10', 'SEEN']);
  });

  it('counts the rows over target and leaves "no signs of life" out of every group', () => {
    const gs = zoneGroups(
      rowsOf([
        item({ zone: 'red', arrivedAt: at(-15) }),
        item({ zone: 'red', arrivedAt: at(-2) }),
        item({ zone: NONE, status: 'awaiting_death_confirmation' }),
      ]),
    );
    expect(gs.find((g) => g.zone === 'red')).toMatchObject({ late: 1, target: 10 });
    expect(gs.flatMap((g) => g.rows)).toHaveLength(2);
  });
});

describe('a nurse lowered Red (ADR 0023)', () => {
  it("reads the nurse's zone from the flag or from a board zone that differs, else null", () => {
    const flag = ['red_lowered_without_doctor'];
    expect(nurseLoweredRed({ confirmedZone: 'green', validationFlags: flag })).toBe('green');
    expect(nurseLoweredRed({ confirmedZone: 'yellow', boardZone: 'red' })).toBe('yellow');
    expect(
      nurseLoweredRed({ confirmedZone: 'red', boardZone: 'red', validationFlags: [] }),
    ).toBeNull();
    expect(nurseLoweredRed({ confirmedZone: 'green' })).toBeNull();
  });

  const lowered = () => {
    const a = item({ zone: 'red', arrivedAt: at(-2) });
    const alerts = new Map([
      [
        a.arrivalId!,
        { reasons: ['red_lowered_without_doctor'], confirmedZone: 'green', serverZone: 'red' },
      ],
    ]);
    return boardRows([a], [], alerts, T)[0];
  };

  it("keeps the row Red, remembers the nurse's zone, and pins it for a doctor", () => {
    const r = lowered();
    expect([r.zone, r.nurseZone, r.rulesZone]).toEqual(['red', 'green', null]);
    expect(needs([r]).map((n) => n.kind)).toEqual(['rules']);
  });

  it('says what the nurse chose and that only a doctor lowers Red', () => {
    const st = rowStatus(lowered(), T);
    expect(st[0].short).toBe('Nurse chose Green');
    expect(st[0].full).toBe(
      'Nurse chose Green; the rules say Red. Only a doctor can lower Red: review the zone.',
    );
    expect(st[0].tone).toBe('critical');
  });
});

describe('needs ("Needs doctor now", pinned above both views)', () => {
  it('holds no signs of life first, then rules more urgent, other triage alerts, Red not seen, unknown zones', () => {
    const up = item({ token: 'UP', zone: 'green' });
    const old = item({ token: 'OLD', zone: 'green' });
    const kinds = needs(
      rowsOf(
        [
          item({ token: 'R1', zone: 'red', arrivedAt: at(-3) }),
          item({ token: 'R2', zone: 'red', arrivedAt: at(-8) }),
          item({ token: 'RS', zone: 'red', responsibleDoctorId: 'dr-1' }),
          item({ token: 'X', zone: 'blue' as BoardItem['zone'] }),
          item({ token: 'G-late', zone: 'green', timerState: 'critical' }),
          old,
          up,
          item({ token: 'NSL', zone: NONE, status: 'awaiting_death_confirmation' }),
        ],
        new Map([
          [up.arrivalId!, { reasons: ['more_urgent'], serverZone: 'red' }],
          [old.arrivalId!, { reasons: ['stale_rule_version'], serverZone: null }],
        ]),
      ),
    ).map((n) => `${n.kind}:${n.row.token}`);
    expect(kinds).toEqual([
      'no_signs_of_life:NSL',
      'rules:UP',
      'alert:OLD',
      'red:R2',
      'red:R1',
      'unknown_zone:X',
    ]);
  });
});

describe('hasAlert (never hidden behind "+N more" or a filter)', () => {
  it('is true for anything someone must act on, false for a quiet row', () => {
    const [quiet, late, due, red] = rowsOf([
      item({ zone: 'green', arrivedAt: at(-10) }),
      item({ zone: 'green', arrivedAt: at(-130) }),
      item({ zone: 'green', nextRetriageDueAt: at(3) }),
      item({ zone: 'red', arrivedAt: at(-1) }),
    ]);
    expect([quiet, late, due, red].map(hasAlert)).toEqual([false, true, true, true]);
  });
});

describe('inGroup ("my zone" filter)', () => {
  it('keeps the chosen group only (an unknown zone counts as Not triaged); "all" keeps everyone', () => {
    const rows = rowsOf([
      item({ zone: 'red' }),
      item({ zone: 'green' }),
      item({ zone: NONE }),
      item({ zone: 'purple' as BoardItem['zone'] }),
    ]);
    expect(inGroup(rows, 'green').map((r) => r.zone)).toEqual(['green']);
    expect(inGroup(rows, 'none').map((r) => r.zone)).toEqual([null, 'purple']);
    expect(inGroup(rows, 'all')).toHaveLength(4);
  });
});

describe('fitColumn ("+N more" in the columns view)', () => {
  const r = (token: string, zone: string) =>
    rowsOf([item({ token, zone: zone as BoardItem['zone'], arrivedAt: at(-1) })])[0];

  it('hides quiet cards from the bottom up', () => {
    const fit = fitColumn([r('A', 'green'), r('B', 'green'), r('C', 'green'), r('D', 'green')], 2);
    expect(fit.shown.map((x) => x.token)).toEqual(['A', 'B']);
    expect(fit.hidden.map((x) => x.token)).toEqual(['C', 'D']);
  });

  it('never hides a card that needs action, even when the column is too short for them', () => {
    const fit = fitColumn([r('Q1', 'green'), r('R1', 'red'), r('Q2', 'green'), r('R2', 'red')], 1);
    expect(fit.shown.map((x) => x.token)).toEqual(['R1', 'R2']);
    expect(fit.hidden.map((x) => x.token)).toEqual(['Q1', 'Q2']);
  });

  it('shows everyone when it fits or the height is not known yet', () => {
    const rows = [r('A', 'green'), r('B', 'green')];
    expect(fitColumn(rows, 5).hidden).toEqual([]);
    expect(fitColumn(rows, Infinity).hidden).toEqual([]);
  });
});

describe('retriageNote (re-triage only when it needs action)', () => {
  const note = (o: Partial<BoardItem>) => retriageNote(rowsOf([item(o)])[0] as BoardRow, T);

  it('words due soon, overdue and critical with minutes; nothing when on time', () => {
    expect(note({ nextRetriageDueAt: at(30) })).toBeNull();
    expect(note({ nextRetriageDueAt: at(4) })).toEqual({
      state: 'due-soon',
      text: 're-triage in 4 min',
    });
    expect(note({ nextRetriageDueAt: at(-8) })).toEqual({
      state: 'overdue',
      text: 're-triage overdue 8 min',
    });
    expect(note({ nextRetriageDueAt: at(-20) })).toEqual({
      state: 'critical',
      text: 'critical · re-triage overdue 20 min',
    });
  });

  it('says critical when the server says so and there is no due time', () => {
    expect(note({ timerState: 'critical' })).toEqual({
      state: 'critical',
      text: 'critical · re-triage overdue',
    });
  });
});

describe('rowStatus (one chip per row, most urgent first)', () => {
  const row = (o: Partial<BoardItem> = {}, alerts: Parameters<typeof boardRows>[2] = new Set()) =>
    boardRows([item(o)], [], alerts, T)[0];

  it('is empty while nothing needs action, and nothing pulses', () => {
    const r = row({ zone: 'green', arrivedAt: at(-30) });
    expect(rowStatus(r, T)).toEqual([]);
    expect(actNow(r, [])).toBe(false);
  });

  it('puts the rules zone first and says "critical" once, in a sentence, never on the chip', () => {
    const a = item({ zone: 'green', arrivedAt: at(-25), timerState: 'critical' });
    const alerts = new Map([[a.arrivalId!, { reasons: ['more_urgent'], serverZone: 'red' }]]);
    const [r] = boardRows([a], [], alerts, T);
    const st = rowStatus(r, T);
    expect(st.map((s) => s.short)).toEqual(['Rules: Red', '15 min over', 'Re-triage overdue']);
    expect(st[0].full).toBe('Triaged Green; the rules say Red. Review the zone.');
    expect(st.some((s) => /critical/i.test(s.short))).toBe(false);
    expect(st.filter((s) => /critical/i.test(s.full))).toHaveLength(2);
    expect(actNow(r, st)).toBe(true);
  });

  it('words re-triage minutes from the due time, and "Triage" before the first one', () => {
    const late = row({ zone: 'yellow', arrivedAt: at(-5), nextRetriageDueAt: at(-6) });
    expect(rowStatus(late, T)).toMatchObject([
      { tone: 'late', short: 'Re-triage 6 min late', full: 'Re-triage overdue by 6 min.' },
    ]);
    const soon = row({ zone: NONE, arrivedAt: at(-1), nextRetriageDueAt: at(4) });
    expect(rowStatus(soon, T)).toMatchObject([{ tone: 'soon', short: 'Triage in 4 min' }]);
  });

  it('says "due now" at the due minute, never "0 min late" or "in 0 min" (workflow defect D1)', () => {
    // Overdue on the server at the due minute: "overdue", never the softer "due now" (review of D1).
    const now = row({ zone: 'yellow', arrivedAt: at(-5), nextRetriageDueAt: at(0) });
    expect(rowStatus(now, T)).toMatchObject([
      { tone: 'late', short: 'Re-triage overdue', full: 'Re-triage overdue.' },
    ]);
    const first = row({ zone: NONE, arrivedAt: at(-1), nextRetriageDueAt: at(0.2) });
    expect(rowStatus(first, T).map((s) => s.short)).toEqual(['Triage due now']);
  });

  it('says a Red patient is not seen when the wait has not run out yet, and pulses it', () => {
    const r = row({ zone: 'red', arrivedAt: at(-3) });
    const st = rowStatus(r, T);
    expect(st).toMatchObject([{ tone: 'critical', short: 'Not seen' }]);
    expect(actNow(r, st)).toBe(true);
  });

  it('fail safe: a critical item always leads, even behind an alert ranked earlier', () => {
    const a = item({ zone: 'green', arrivedAt: at(-300) });
    const alerts = new Map([[a.arrivalId!, { reasons: ['offline_conflict'] }]]);
    const [r] = boardRows([a], [], alerts, T);
    const st = rowStatus(r, T);
    expect(st[0]).toMatchObject({ tone: 'critical', short: '3 h 00 over' });
    expect(st.map((s) => s.short)).toContain('Check triage');
  });

  it('never calls a re-triage "late" by minutes still to come when the server already says overdue', () => {
    const r = row({
      zone: 'yellow',
      arrivedAt: at(-5),
      nextRetriageDueAt: at(5),
      timerState: 'overdue',
    });
    expect(rowStatus(r, T)).toMatchObject([
      { tone: 'late', short: 'Re-triage overdue', full: 'Re-triage overdue.' },
    ]);
  });

  it('treats a timer state it does not know as critical', () => {
    const r = { ...row({ zone: 'yellow', arrivedAt: at(-5) }), timer: 'paused' as never };
    expect(rowStatus(r, T)[0]).toMatchObject({ tone: 'critical', short: 'Re-triage overdue' });
  });

  it('no signs of life is one critical chip, and it pulses', () => {
    const r = row({ zone: NONE, arrivedAt: at(-2), status: 'awaiting_death_confirmation' });
    const st = rowStatus(r, T);
    expect(st).toMatchObject([{ tone: 'critical', short: 'No signs of life' }]);
    expect(actNow(r, st)).toBe(true);
  });

  it('asks to check a zone this workstation does not know', () => {
    const r = row({ zone: 'blue' as never, arrivedAt: at(-2) });
    expect(rowStatus(r, T).map((s) => s.short)).toContain('Check zone');
  });

  it('counts down to the target once the wait nears it', () => {
    const r = row({ zone: 'yellow', arrivedAt: at(-24) });
    expect(rowStatus(r, T)).toMatchObject([{ tone: 'soon', short: '6 min to target' }]);
  });

  it('a seen patient has no wait items', () => {
    const r = row({ zone: 'red', arrivedAt: at(-40), responsibleDoctorId: 'd-1' });
    expect(rowStatus(r, T)).toEqual([]);
  });

  describe('decided, not yet left the ED (ADR 0025 §7)', () => {
    it('an admitted patient says "Waiting for bed" with the boarding clock, quietly', () => {
      const r = row({
        zone: 'yellow',
        arrivedAt: at(-300),
        status: 'decided',
        stage: 'decided',
        decision: { kind: 'admitted_ward', at: at(-130) },
      });
      expect(r.seen).toBe(true);
      expect(r.decision).toEqual({
        admitted: true,
        death: false,
        word: 'Admitted · ward',
        short: null,
        at: at(-130),
      });
      expect(rowStatus(r, T)).toMatchObject([
        { tone: 'note', icon: 'bed', short: 'Waiting for bed 2 h 10' },
      ]);
      expect(rowStatus(r, T)[0]!.full).toContain('Admitted · ward 2 h 10 ago');
      expect(actNow(r, rowStatus(r, T))).toBe(false);
    });

    it('any other decision says the decision and "not left"', () => {
      const r = row({
        status: 'decided',
        stage: 'decided',
        decision: { kind: 'discharged', at: at(-25) },
      });
      expect(rowStatus(r, T)).toMatchObject([
        { tone: 'note', short: 'Discharged · not left 25 min' },
      ]);
    });

    it('a death says the body is still in the ED, never a bed; a long decision keeps its time on the chip', () => {
      const died = row({ status: 'decided', decision: { kind: 'died_in_ed', at: at(-25) } });
      expect(rowStatus(died, T)).toMatchObject([
        { tone: 'note', icon: 'clock', short: 'Body in ED 25 min' },
      ]);
      const referred = row({
        status: 'decided',
        decision: { kind: 'referred_higher_centre', at: at(-65) },
      });
      expect(rowStatus(referred, T)[0]).toMatchObject({ short: 'Referred · not left 65 min' });
      expect(rowStatus(referred, T)[0]!.full).toContain('Referred to higher centre');
    });

    it('a decided boarder past 24 h is not labelled "open · check"', () => {
      const r = row({
        zone: 'red',
        status: 'decided',
        arrivedAt: at(-26 * 60),
        decision: { kind: 'admitted_icu', at: at(-60) },
      });
      expect(openLong(r)).toBeNull();
    });

    it('fail safe: a decision this app does not know, or with no time, still shows (never hidden)', () => {
      const unknown = row({
        status: 'decided',
        decision: { kind: 'transferred_by_air' as unknown as 'discharged', at: at(-5) },
      });
      expect(rowStatus(unknown, T)).toMatchObject([{ short: 'Decided · not left 5 min' }]);
      const noTime = row({ status: 'decided', decision: { kind: 'discharged', at: '' } });
      expect(rowStatus(noTime, T)).toMatchObject([{ short: 'Discharged · not left' }]);
      const noDecision = row({ status: 'decided' });
      expect(rowStatus(noDecision, T)).toMatchObject([
        { tone: 'note', short: 'Decided · not left' },
      ]);
    });

    it('fail safe: the re-triage timer still leads, the quiet chip comes after', () => {
      const r = row({
        zone: 'red',
        status: 'decided',
        timerState: 'critical',
        decision: { kind: 'admitted_icu', at: at(-10) },
      });
      const st = rowStatus(r, T);
      expect(st[0]).toMatchObject({ tone: 'critical' });
      expect(st.at(-1)).toMatchObject({ tone: 'note', short: 'Waiting for bed 10 min' });
    });
  });
});

describe('shortDoctor (the "With" name where space is short)', () => {
  it('keeps the title and surname, and the first initial', () => {
    expect(shortDoctor('Dr Joseph Varghese')).toBe('Dr J Varghese');
    expect(shortDoctor('Dr. Lakshmi Jose')).toBe('Dr L Jose');
    expect(shortDoctor('Hari')).toBe('Dr Hari');
    expect(shortDoctor('  ')).toBe('');
  });
});

describe('who triaged, for the row chip (ADR 0022)', () => {
  it('says the role and the name, and the whole sentence', () => {
    expect(triagedByChip({ triagedByName: 'Asha R', triagedByRole: 'Nurse' })).toEqual({
      short: 'by Nurse Asha R',
      full: 'Triaged by Nurse Asha R',
    });
    expect(triagedByChip({ triagedByName: 'Dr Anil K', triagedByRole: 'Doctor' })).toEqual({
      short: 'by Dr Anil K',
      full: 'Triaged by Dr Anil K',
    });
  });

  it('still names the role when the site cannot name the person', () => {
    expect(triagedByChip({ triagedByName: null, triagedByRole: 'Nurse' })).toEqual({
      short: 'by a nurse',
      full: 'Triaged by a nurse',
    });
  });

  it('names nobody before the first triage', () => {
    expect(triagedByChip({ triagedByName: null, triagedByRole: null })).toBeNull();
  });
});

describe('open over 24 h: "check: still here?" (ADR 0024 §1)', () => {
  const DAY = 24 * 60;
  const row = (o: Partial<BoardItem>) => boardRows([item(o)], [], new Set(), T)[0]!;

  it('one named constant: 24 h', () => {
    expect(STUCK_AFTER_MIN).toBe(DAY);
  });

  it('an arrival open more than 24 h is set aside; at 24 h or less it is not', () => {
    expect(stuck(row({ zone: 'yellow', arrivedAt: at(-DAY - 1) }))).toBe(true);
    expect(stuck(row({ zone: 'yellow', arrivedAt: at(-DAY) }))).toBe(false);
    expect(stuck(row({ zone: NONE, stage: 'registered', arrivedAt: at(-26 * DAY) }))).toBe(true);
  });

  it('fail safe: never a Red, rules-say-Red, or no-signs-of-life arrival, nor one with no arrival time', () => {
    expect(stuck(row({ zone: 'red', arrivedAt: at(-26 * DAY) }))).toBe(false);
    const rules = boardRows(
      [item({ arrivalId: 'r1', zone: 'green', arrivedAt: at(-26 * DAY) })],
      [],
      new Map([['r1', { reasons: ['rules_more_urgent'], serverZone: 'red' }]]),
      T,
    )[0]!;
    expect(stuck(rules)).toBe(false);
    expect(
      stuck(row({ zone: NONE, status: 'awaiting_death_confirmation', arrivedAt: at(-2 * DAY) })),
    ).toBe(false);
    expect(stuck(row({ zone: 'green', arrivedAt: undefined, waitingMinutes: 3 * DAY }))).toBe(
      false,
    );
  });

  it('a decided patient (waiting for a bed, or not yet gone) is never set aside: the decision is known', () => {
    expect(
      stuck(
        row({
          zone: 'yellow',
          status: 'decided',
          arrivedAt: at(-2 * DAY),
          decision: { kind: 'admitted_ward', at: at(-DAY - 60) },
        }),
      ),
    ).toBe(false);
  });

  it('fail safe: an arrival time that is not a date is never set aside, whatever the server wait says', () => {
    expect(stuck(row({ zone: 'green', arrivedAt: 'not a date', waitingMinutes: 3 * DAY }))).toBe(
      false,
    );
  });

  it('openLong labels a Red kept on screen: "open 26 d · check"', () => {
    expect(openLong(row({ zone: 'red', arrivedAt: at(-26 * DAY - 30) }))).toBe('open 26 d · check');
    expect(openLong(row({ zone: 'red', arrivedAt: at(-60) }))).toBeNull();
  });

  it("splitStuck keeps the board's rows in order and lists the set-aside oldest first", () => {
    const rows = boardRows(
      [
        item({ token: '201', arrivedAt: at(-30) }),
        item({ token: '202', arrivedAt: at(-2 * DAY) }),
        item({ token: '203', zone: 'red', arrivedAt: at(-3 * DAY) }),
        item({ token: '204', arrivedAt: at(-5 * DAY) }),
      ],
      [],
      new Set(),
      T,
    );
    const { current, stuck: aside } = splitStuck(rows);
    expect(current.map((r) => r.token)).toEqual(['201', '203']);
    expect(aside.map((r) => r.token)).toEqual(['204', '202']);
  });
});

describe('untriaged wait: triage overdue after 10 min (ADR 0024 §3)', () => {
  const row = (min: number) =>
    boardRows(
      [item({ zone: NONE, stage: 'registered', arrivedAt: at(-min) })],
      [],
      new Set(),
      T,
    )[0]!;

  it('one named constant: 10 min (the Red target)', () => {
    expect(TRIAGE_TARGET_MIN).toBe(10);
  });

  it('quiet up to 10 min, late after it, critical past twice it; needs action, so never hidden', () => {
    expect(waitState(row(7)).level).toBe('ok');
    expect(waitState(row(9)).level).toBe('due');
    expect(hasAlert(row(10))).toBe(false);
    expect(waitState(row(11)).level).toBe('over');
    expect(hasAlert(row(11))).toBe(true);
    expect(waitState(row(118)).level).toBe('critical');
    expect(fitColumn([row(118), row(1), row(2)], 1).shown.map((r) => r.waitingMin)).toEqual([118]);
  });

  it('the chip says "Triage overdue N min" (minutes past the target), violet, never "for a doctor"', () => {
    const [s] = rowStatus(row(118), T);
    expect(s).toMatchObject({ tone: 'critical', short: 'Triage overdue 108 min' });
    expect(s!.full).toContain('Not triaged');
    expect(s!.full).not.toContain('doctor');
    expect(rowStatus(row(15), T)[0]).toMatchObject({ tone: 'late', short: 'Triage overdue 5 min' });
  });

  it('a nurse acts, not a doctor: not in "Needs doctor now"', () => {
    expect(needs([row(118)])).toEqual([]);
  });

  it('the Not triaged group carries the 10 min target and counts who is over it', () => {
    const g = zoneGroups([row(118), row(3)]).find((x) => x.zone === 'none')!;
    expect(g.target).toBe(10);
    expect(g.late).toBe(1);
  });

  it('a triaged Black arrival has no triage wait', () => {
    const b = boardRows([item({ zone: 'black', arrivedAt: at(-60) })], [], new Set(), T)[0]!;
    expect(waitState(b).level).toBe('none');
  });
});

describe('long durations on the board (ADR 0024 §2)', () => {
  it('a re-triage 26 days late reads "Re-triage 26 d late"; a wait over target in days', () => {
    const r = boardRows(
      [
        item({
          zone: 'yellow',
          arrivedAt: at(-37931),
          timerState: 'overdue',
          nextRetriageDueAt: at(-37899),
        }),
      ],
      [],
      new Set(),
      T,
    )[0]!;
    const shorts = rowStatus(r, T).map((s) => s.short);
    expect(shorts).toContain('Re-triage 26 d late');
    expect(shorts).toContain('26 d over');
    expect(retriageNote(r, T)?.text).toBe('critical · re-triage overdue 26 d');
    // The chips' spoken text (their accessible description) reads days too, never "37899 min".
    for (const c of rowStatus(r, T)) expect(c.full).not.toMatch(/\d{4,}\s*min/);
  });

  it('the token of an earlier IST day carries its date', () => {
    const [old, today] = boardRows(
      [item({ arrivedAt: '2026-10-27T10:00:00Z' }), item({ arrivedAt: at(-5) })],
      [],
      new Set(),
      T,
    );
    expect(old!.tokenDay).toBe('27 Oct');
    expect(tokenText(old!)).toBe(`${old!.token} · 27 Oct`);
    expect(today!.tokenDay).toBeNull();
    expect(tokenText(today!)).toBe(today!.token);
  });
});

describe('calls and presumed left (ADR 0026)', () => {
  const DAY = 24 * 60;
  const row = (o: Partial<BoardItem>) => boardRows([item(o)], [], new Set(), T)[0]!;
  const call = (r: BoardRow) => rowStatus(r, T).find((s) => s.icon === 'call');

  it('counts calls quietly, then asks a nurse to check the hall after the third', () => {
    expect(call(row({}))).toBeUndefined();
    expect(call(row({ calls: 2 }))).toEqual(
      expect.objectContaining({ tone: 'note', short: 'Called 2×' }),
    );
    const presumed = call(row({ calls: 3, presumedLeft: true }))!;
    expect(presumed.tone).toBe('late');
    expect(presumed.short).toBe('Presumed left');
    expect(presumed.full).toContain('Check the waiting area');
  });

  it('fail safe: presumed left changes nothing else on the row: same zone, group, timer and place', () => {
    const plain = row({ arrivalId: 'p', zone: 'yellow', timerState: 'overdue' });
    const presumed = row({
      arrivalId: 'p',
      zone: 'yellow',
      timerState: 'overdue',
      calls: 3,
      presumedLeft: true,
    });
    expect(presumed.zone).toBe(plain.zone);
    expect(presumed.timer).toBe(plain.timer);
    expect(stuck(presumed)).toBe(false);
    // The re-triage chip still leads: a hall check never hides a late re-triage.
    expect(rowStatus(presumed, T)[0]!.short).toBe(rowStatus(plain, T)[0]!.short);
  });

  it('"Mark left" only on a set-aside row no doctor has seen', () => {
    expect(canMarkLeft(row({ zone: 'yellow', arrivedAt: at(-DAY - 1) }))).toBe(true);
    expect(canMarkLeft(row({ zone: 'yellow', arrivedAt: at(-60) }))).toBe(false);
    expect(
      canMarkLeft(row({ zone: 'yellow', arrivedAt: at(-DAY - 1), status: 'in_treatment' })),
    ).toBe(false);
    expect(canMarkLeft(row({ zone: 'red', arrivedAt: at(-2 * DAY) }))).toBe(false);
  });
});

describe('a recorded death: "Deceased · body in the ED" (ADR 0027 §8)', () => {
  const DAY = 24 * 60;
  const rows = (items: BoardItem[]) => boardRows(items, [], new Set(), T);
  const died = (o: Partial<BoardItem> = {}) =>
    item({
      zone: 'black',
      status: 'decided',
      stage: 'decided',
      firstDoctorAt: at(-20),
      decision: { kind: 'died_in_ed', at: at(-10), doctorName: 'Dr Anil K' },
      ...o,
    });

  it('leaves the zone groups, Not triaged and "Needs doctor now", oldest death first', () => {
    const all = rows([
      item({ token: '301', zone: 'red' }),
      died({ token: '302', decision: { kind: 'died_in_ed', at: at(-5) } }),
      died({ token: '303', zone: 'black', decision: { kind: 'brought_dead', at: at(-15) } }),
    ]);
    const { current, deceased } = splitStuck(all);
    expect(current.map((r) => r.token)).toEqual(['301']);
    expect(deceased.map((r) => r.token)).toEqual(['303', '302']);
    expect(zoneGroups(current).flatMap((g) => g.rows.map((r) => r.token))).toEqual(['301']);
    expect(needs(all).map((n) => n.row.token)).toEqual(['301']);
  });

  it('a body is never set aside as open over 24 h: it stays in its own group until Left ED', () => {
    const { stuck: aside, deceased } = splitStuck(rows([died({ arrivedAt: at(-2 * DAY) })]));
    expect(aside).toEqual([]);
    expect(deceased).toHaveLength(1);
  });

  it('fail safe: only a recorded death moves a row; the desk flag and Black without a decision stay on the board', () => {
    const { current, deceased } = splitStuck(
      rows([
        item({
          token: '311',
          zone: NONE,
          status: 'awaiting_death_confirmation',
          stage: 'registered',
        }),
        item({ token: '312', zone: 'black', status: 'waiting' }),
      ]),
    );
    expect(deceased).toEqual([]);
    expect(current.map((r) => r.token)).toEqual(['311', '312']);
  });

  it('says who reported it and that the death register confirms it (ADR 0027 §6)', () => {
    expect(deceasedLine(rows([died()])[0]!)).toBe(
      'Reported by Dr Anil K · confirm in the death register',
    );
    expect(deceasedLine(rows([died({ decision: { kind: 'died_in_ed', at: at(-1) } })])[0]!)).toBe(
      'Reported by a doctor · confirm in the death register',
    );
  });
});

describe('the MLC badge (ADR 0027 §5)', () => {
  it('reads MLC? when possible, MLC when confirmed, nothing when cleared or never raised', () => {
    const [possible, confirmed, none] = boardRows(
      [item({ mlc: 'possible' }), item({ mlc: 'confirmed' }), item({ mlc: null })],
      [],
      new Set(),
      T,
    );
    expect(mlcBadge(possible!)).toEqual({ short: 'MLC?', full: 'Possible medico-legal case' });
    expect(mlcBadge(confirmed!)).toEqual({ short: 'MLC', full: 'Medico-legal case (confirmed)' });
    expect(mlcBadge(none!)).toBeNull();
  });
});
