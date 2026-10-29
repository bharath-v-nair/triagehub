import {
  type DeviceDue,
  type RetriageRow,
  dueAfter,
  mergeRetriage,
  sortRetriage,
  timerState,
} from './retriage';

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

describe('sortRetriage (an overdue re-triage is never sorted out of view)', () => {
  it('puts critical, then overdue, then due soon, then on time first, each by due time', () => {
    const rows: RetriageRow[] = [
      { arrivalId: 'a', token: '1', zone: 'red', dueAt: at(20) },
      { arrivalId: 'b', token: '2', zone: 'green', dueAt: at(-3) },
      { arrivalId: 'c', token: '3', zone: 'red', dueAt: at(2) },
      { arrivalId: 'd', token: '4', zone: 'green', dueAt: at(-30) },
      { arrivalId: 'e', token: '5', zone: 'yellow', dueAt: at(-1) },
      { arrivalId: 'f', token: '6', zone: null, dueAt: null },
    ];
    expect(sortRetriage(rows, T).map((r) => [r.token, r.state])).toEqual([
      ['6', 'critical'],
      ['4', 'critical'],
      ['2', 'overdue'],
      ['5', 'overdue'],
      ['3', 'due_soon'],
      ['1', 'on_time'],
    ]);
  });
});

describe('mergeRetriage (server list + triages saved on this tablet)', () => {
  const server = (items: { arrivalId: string; dueAt: string }[], fetchedAt: number) => ({
    fetchedAt,
    items: items.map((i) => ({
      arrivalId: i.arrivalId,
      token: 't' + i.arrivalId,
      zone: 'red' as const,
      nextRetriageDueAt: i.dueAt,
    })),
  });
  const device = (d: Partial<DeviceDue> & { arrivalId: string }): DeviceDue => ({
    token: 'd' + d.arrivalId,
    zone: 'green',
    performedAt: at(0),
    dueAt: at(60),
    unsent: false,
    ...d,
  });

  it('shows the server list when the tablet has nothing newer', () => {
    const rows = mergeRetriage(server([{ arrivalId: 'a', dueAt: at(-2) }], T), []);
    expect(rows).toEqual([
      expect.objectContaining({ arrivalId: 'a', dueAt: at(-2), unsent: false }),
    ]);
  });

  it('a triage saved here after the fetch replaces the server row', () => {
    const rows = mergeRetriage(server([{ arrivalId: 'a', dueAt: at(-2) }], T), [
      device({ arrivalId: 'a', performedAt: at(1), dueAt: at(61), unsent: true }),
    ]);
    expect(rows).toEqual([
      expect.objectContaining({ arrivalId: 'a', dueAt: at(61), unsent: true }),
    ]);
  });

  it('keeps a not-yet-due tablet triage the server does not list yet, so offline reminders still fire', () => {
    const rows = mergeRetriage(server([], T + 60_000), [device({ arrivalId: 'b', dueAt: at(60) })]);
    expect(rows.map((r) => r.arrivalId)).toEqual(['b']);
  });

  it('keeps an unsent tablet triage whatever the server says', () => {
    const rows = mergeRetriage(server([], T + 120 * 60_000), [
      device({ arrivalId: 'b', dueAt: at(60), unsent: true }),
    ]);
    expect(rows.map((r) => r.arrivalId)).toEqual(['b']);
  });

  it('drops a sent tablet triage once a fetch after its due time no longer lists it (closed or re-triaged elsewhere)', () => {
    const rows = mergeRetriage(server([], T + 61 * 60_000), [
      device({ arrivalId: 'b', dueAt: at(60) }),
    ]);
    expect(rows).toEqual([]);
  });

  it('shows the tablet rows when the list was never fetched', () => {
    expect(mergeRetriage(null, [device({ arrivalId: 'c' })]).map((r) => r.arrivalId)).toEqual([
      'c',
    ]);
  });
});
