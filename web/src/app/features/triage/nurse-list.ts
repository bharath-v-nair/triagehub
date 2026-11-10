import type { BoardRow } from '../board/board';
import { type TimerState, timerState } from './retriage';

/** A triage saved on this tablet, with the due time it sets (and what the tablet knows of the patient). */
export interface DeviceTriage {
  arrivalId: string;
  token: string;
  /** The tablet's own stub id: the server joins it to the desk's arrival with the same token (ADR 0015 B4). */
  stub?: boolean;
  zone: string | null;
  performedAt: string;
  dueAt: string;
  /** Saved here and not yet accepted by the server. */
  unsent: boolean;
  identity?: { name: string; age: string; ageUnit: 'years' | 'months'; sex: string | null };
  /** "Triaged by …" as saved with the triage (ADR 0022); absent on triages saved before step R1. */
  triagedBy?: string;
}

export interface NurseRow {
  arrivalId: string;
  token: string;
  name: string;
  sex: string;
  ageYears: number | null;
  zone: string | null;
  dueAt: string | null;
  /** The re-triage timer, or "awaiting" before the first triage. */
  state: TimerState | 'awaiting';
  arrivedAt: string | null;
  waitingMin: number | null;
  unsent: boolean;
  stub: boolean;
  /** Flagged at the desk "no signs of life · doctor now" (ADR 0015 B10, ADR 0019 §12). */
  noSignsOfLife: boolean;
  /** "Triaged by Dr X / Nurse Y" (ADR 0022) for the latest triage; empty before the first. */
  triagedBy: string;
}

export type GroupZone = 'none' | 'red' | 'yellow' | 'green' | 'black';
export interface NurseGroup {
  zone: GroupZone;
  rows: NurseRow[];
}

const MIN = 60_000;
const STUB_KEEP_MS = 12 * 60 * MIN;
const URGENCY: Record<TimerState, number> = { critical: 0, overdue: 1, due_soon: 2, on_time: 3 };
const ORDER: GroupZone[] = ['none', 'red', 'yellow', 'green', 'black'];

function fromBoard(b: BoardRow, now: number, triagedBy: string): NurseRow {
  const triaged = b.zone !== null || b.stage !== 'registered';
  return {
    arrivalId: b.arrivalId,
    token: b.token,
    name: b.name,
    sex: b.sex,
    ageYears: b.ageYears,
    zone: b.zone,
    dueAt: b.dueAt,
    // Before the first triage there is no re-triage timer; after it, the tablet's own count from the due time, never
    // less urgent than the server's (boardRows), and a zone with no due time is critical.
    state: !triaged ? 'awaiting' : b.dueAt ? worst(timerState(b.dueAt, now), b.timer) : 'critical',
    arrivedAt: b.arrivedAt || null,
    waitingMin: b.waitingMin,
    unsent: false,
    stub: false,
    noSignsOfLife: b.status === 'awaiting_death_confirmation',
    triagedBy,
  };
}

function worst(a: TimerState, b: TimerState): TimerState {
  return URGENCY[b] < URGENCY[a] ? b : a;
}

/**
 * The nurse's list (S4): every open arrival of the site from the board (so the desk's new patients appear here, audit
 * B2, with their name, sex and age, B3), and the triages saved on this tablet on top of it until the board can be
 * trusted to show them: while unsent, while newer than the board, and a stub until the board lists its token. A sent
 * triage of an arrival that a later board does not list was closed elsewhere. Fail safe: when unsure, the row stays.
 */
export function nurseList(
  board: BoardRow[],
  fetchedAt: number | null,
  device: DeviceTriage[],
  now: number,
  /** The board's latest triage author per arrival ("Triaged by …"). */
  authors: ReadonlyMap<string, string> = new Map(),
): NurseRow[] {
  const rows = new Map(
    board.map((b) => [b.arrivalId, fromBoard(b, now, authors.get(b.arrivalId) ?? '')]),
  );
  const byToken = new Map(board.map((b) => [b.token.toUpperCase(), b.arrivalId]));
  const fetched = fetchedAt ?? -Infinity;

  const latest = new Map<string, DeviceTriage>();
  for (const d of device) {
    const seen = latest.get(d.arrivalId);
    if (!seen || seen.performedAt < d.performedAt) latest.set(d.arrivalId, d);
  }
  for (const d of latest.values()) {
    // A stub whose token the board lists is that desk arrival (the server joins them on sync).
    const id = (d.stub && byToken.get(d.token.toUpperCase())) || d.arrivalId;
    const listed = rows.get(id);
    const newer = Date.parse(d.performedAt) > fetched;
    const keepStub = !!d.stub && !listed && now - Date.parse(d.performedAt) < STUB_KEEP_MS;
    if (!(d.unsent || newer || keepStub)) continue;
    rows.set(id, {
      arrivalId: id,
      token: listed?.token ?? d.token,
      name: listed?.name || d.identity?.name || '',
      sex: listed?.sex || d.identity?.sex || '',
      ageYears:
        listed?.ageYears ??
        (d.identity?.ageUnit === 'years' && d.identity.age ? Number(d.identity.age) : null),
      zone: d.zone,
      dueAt: d.dueAt,
      state: timerState(d.dueAt, now),
      arrivedAt: listed?.arrivedAt ?? null,
      waitingMin: listed?.waitingMin ?? null,
      unsent: d.unsent,
      stub: !!d.stub && !listed,
      noSignsOfLife: listed?.noSignsOfLife ?? false,
      // The triage on show is the one saved here: its author as saved, never whoever is signed in now.
      triagedBy: d.triagedBy ?? '',
    });
  }
  return [...rows.values()];
}

const groupOf = (z: string | null): GroupZone =>
  z === 'red' || z === 'yellow' || z === 'green' || z === 'black' ? z : 'none';

function compare(a: NurseRow, b: NurseRow): number {
  if (a.state === 'awaiting' || b.state === 'awaiting') {
    // Not triaged: "no signs of life" first, then the longest wait (an unknown wait counts as the longest).
    return (
      Number(b.noSignsOfLife) - Number(a.noSignsOfLife) ||
      (b.waitingMin ?? Infinity) - (a.waitingMin ?? Infinity)
    );
  }
  const due = (r: NurseRow) => (r.dueAt ? Date.parse(r.dueAt) : -Infinity);
  return URGENCY[a.state] - URGENCY[b.state] || due(a) - due(b);
}

/** Not triaged first (an unknown zone with it: most urgent, never least), then Red, Yellow, Green; empty groups left out. */
export function nurseGroups(rows: NurseRow[]): NurseGroup[] {
  return ORDER.map((zone) => ({
    zone,
    rows: rows.filter((r) => groupOf(r.zone) === zone).sort(compare),
  })).filter((g) => g.rows.length > 0);
}
