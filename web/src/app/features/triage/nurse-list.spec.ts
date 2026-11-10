import type { BoardRow } from '../board/board';
import { type DeviceTriage, nurseGroups, nurseList } from './nurse-list';

const T = Date.parse('2026-11-05T10:00:00Z');
const at = (min: number) => new Date(T + min * 60_000).toISOString();
let n = 0;

function board(over: Partial<BoardRow> = {}): BoardRow {
  n++;
  return {
    arrivalId: crypto.randomUUID(),
    token: String(n).padStart(3, '0'),
    name: `Synthetic ${n}`,
    ageYears: 40,
    sex: 'female',
    complaint: null,
    zone: null,
    arrivedAt: at(-10),
    waitingMin: 10,
    stage: 'registered',
    timer: 'on_time',
    dueAt: null,
    alert: false,
    alertReasons: [],
    rulesZone: null,
    status: 'waiting',
    noSignsOfLife: false,
    doctorId: null,
    seen: false,
    ...over,
  };
}

function device(over: Partial<DeviceTriage> = {}): DeviceTriage {
  return {
    arrivalId: crypto.randomUUID(),
    token: 'T2-01',
    zone: 'yellow',
    performedAt: at(-1),
    dueAt: at(29),
    unsent: false,
    ...over,
  };
}

describe('nurseList (S4: every open arrival, with this tablet triages on top)', () => {
  it('lists not-triaged arrivals from the board with name, sex and age (audit B2, B3)', () => {
    const fresh = board({ name: 'Synthetic Meera', sex: 'female', ageYears: 34 });
    const [row] = nurseList([fresh], T, [], T);
    expect(row).toMatchObject({
      arrivalId: fresh.arrivalId,
      name: 'Synthetic Meera',
      sex: 'female',
      ageYears: 34,
      zone: null,
      state: 'awaiting',
    });
  });

  it('works the re-triage timer out on the tablet from the due time', () => {
    const red = board({ zone: 'red', stage: 'triaged', dueAt: at(-20), timer: 'on_time' });
    expect(nurseList([red], T, [], T)[0].state).toBe('critical');
    // A zone with no due time is critical, never on time (fail safe).
    const lost = board({ zone: 'yellow', stage: 'triaged', dueAt: null, timer: 'on_time' });
    expect(nurseList([lost], T, [], T)[0].state).toBe('critical');
  });

  it('shows a triage saved here before the board has it, with its zone and due time', () => {
    const waiting = board();
    const mine = device({
      arrivalId: waiting.arrivalId,
      token: waiting.token,
      zone: 'red',
      performedAt: at(1),
      dueAt: at(16),
      unsent: true,
    });
    const [row] = nurseList([waiting], T, [mine], T + 2 * 60_000);
    expect(row).toMatchObject({ zone: 'red', dueAt: at(16), unsent: true, name: waiting.name });
  });

  it('keeps the board when it was fetched after the tablet triage was sent', () => {
    const triaged = board({ zone: 'yellow', stage: 'triaged', dueAt: at(20) });
    const old = device({ arrivalId: triaged.arrivalId, zone: 'green', performedAt: at(-5) });
    expect(nurseList([triaged], T, [old], T)[0]).toMatchObject({ zone: 'yellow', dueAt: at(20) });
  });

  it('drops a sent triage whose arrival a later board no longer lists (closed elsewhere)', () => {
    const closed = device({ performedAt: at(-30), dueAt: at(-15) });
    expect(nurseList([], T, [closed], T)).toEqual([]);
    // Unsent, or newer than the board: it stays.
    expect(nurseList([], T, [{ ...closed, unsent: true }], T)).toHaveLength(1);
    expect(nurseList([], T, [device({ performedAt: at(1) })], T)).toHaveLength(1);
  });

  it('keeps a tablet stub until the board lists its token (the server merged it)', () => {
    const stub = device({ stub: true, token: '058', performedAt: at(-20), dueAt: at(10) });
    expect(nurseList([], T, [stub], T)).toHaveLength(1);
    const merged = board({ token: '058', zone: 'yellow', stage: 'triaged', dueAt: at(10) });
    const rows = nurseList([merged], T, [stub], T);
    expect(rows).toHaveLength(1);
    expect(rows[0].arrivalId).toBe(merged.arrivalId);
  });

  it("says who triaged each patient (ADR 0022): the board's author, or the author saved with a newer triage here", () => {
    const byDoctor = board({ zone: 'red', stage: 'triaged', dueAt: at(5) });
    const byHere = board({ zone: 'green', stage: 'triaged', dueAt: at(50) });
    const waiting = board();
    const authors = new Map([
      [byDoctor.arrivalId, 'Triaged by Dr Anil K'],
      [byHere.arrivalId, 'Triaged by Nurse Asha R'],
    ]);
    // Saved here by Dr Meera S; whoever is signed in now (after a person switch) does not change it.
    const mine = device({
      arrivalId: byHere.arrivalId,
      performedAt: at(1),
      unsent: true,
      triagedBy: 'Triaged by Dr Meera S',
    });
    const older = device({ performedAt: at(1), unsent: true });

    const rows = nurseList([byDoctor, byHere, waiting], T, [mine, older], T + 120_000, authors);

    const by = (id: string) => rows.find((r) => r.arrivalId === id)?.triagedBy;
    expect(by(byDoctor.arrivalId)).toBe('Triaged by Dr Anil K');
    expect(by(byHere.arrivalId)).toBe('Triaged by Dr Meera S');
    expect(by(waiting.arrivalId)).toBe('');
    // A triage saved here before the author was kept names nobody rather than the wrong person.
    expect(by(older.arrivalId)).toBe('');
  });

  it('marks an arrival flagged "no signs of life" (ADR 0019 §12)', () => {
    const row = nurseList([board({ status: 'awaiting_death_confirmation' })], T, [], T)[0];
    expect(row.noSignsOfLife).toBe(true);
  });
});

describe('nurseGroups (Not triaged, then Red, Yellow, Green; most urgent first)', () => {
  it('groups in zone order, with not triaged first and an unknown zone in it (fail safe)', () => {
    const rows = nurseList(
      [
        board({ zone: 'green', stage: 'triaged', dueAt: at(40) }),
        board({ zone: 'red', stage: 'triaged', dueAt: at(10) }),
        board({ zone: 'purple', stage: 'triaged', dueAt: at(10) }),
        board(),
        board({ zone: 'yellow', stage: 'triaged', dueAt: at(25) }),
      ],
      T,
      [],
      T,
    );
    expect(nurseGroups(rows).map((g) => [g.zone, g.rows.length])).toEqual([
      ['none', 2],
      ['red', 1],
      ['yellow', 1],
      ['green', 1],
    ]);
  });

  it('puts overdue before on time within a zone, and the longest wait first before triage', () => {
    const late = board({ zone: 'green', stage: 'triaged', dueAt: at(-3) });
    const soon = board({ zone: 'green', stage: 'triaged', dueAt: at(30) });
    const waitedLong = board({ arrivedAt: at(-40), waitingMin: 40 });
    const justCame = board({ arrivedAt: at(-2), waitingMin: 2 });
    const dead = board({ arrivedAt: at(-1), waitingMin: 1, status: 'awaiting_death_confirmation' });
    const groups = nurseGroups(nurseList([soon, justCame, late, waitedLong, dead], T, [], T));
    expect(groups[0].rows.map((r) => r.arrivalId)).toEqual([
      dead.arrivalId,
      waitedLong.arrivalId,
      justCame.arrivalId,
    ]);
    expect(groups[1].rows.map((r) => r.arrivalId)).toEqual([late.arrivalId, soon.arrivalId]);
  });
});
