import type { Schemas } from '../../core/api/api';

export type TimerState = 'on_time' | 'due_soon' | 'overdue' | 'critical';
export type Zone = Schemas['Zone'];
type Intervals = Schemas['RuleVersion']['retriageMinutes'];

const MIN = 60_000;
const RANK: Record<TimerState, number> = { critical: 0, overdue: 1, due_soon: 2, on_time: 3 };
/** With no rule version the shortest G.O. interval applies to every zone (LLD §4.3). */
const FALLBACK_MINUTES = 15;

/**
 * The server's rule (LLD §4.3, `RetriageTimer.State`) on the device, so reminders keep working offline (review S12):
 * on time until 5 min before the due time, due soon, overdue from it, critical 15 min after. A missing or unreadable due
 * time is critical: it can never hide a patient.
 */
export function timerState(dueAt: string | null | undefined, now: number): TimerState {
  const due = dueAt ? Date.parse(dueAt) : NaN;
  if (Number.isNaN(due)) return 'critical';
  if (now >= due + 15 * MIN) return 'critical';
  if (now >= due) return 'overdue';
  if (now >= due - 5 * MIN) return 'due_soon';
  return 'on_time';
}

/** Next re-triage after a triage: the shortest interval of the zones given; an unknown zone or interval counts as the shortest. */
export function dueAfter(
  performedAt: string,
  zones: string[],
  minutes: Intervals | undefined,
): string {
  const all = [minutes?.red, minutes?.yellow, minutes?.green];
  const known = all.every((m) => typeof m === 'number' && m > 0) ? (all as number[]) : null;
  const shortest = known ? Math.min(...known) : FALLBACK_MINUTES;
  const per = zones.map((z) =>
    known && (z === 'red' || z === 'yellow' || z === 'green') ? minutes![z]! : shortest,
  );
  return new Date(
    Date.parse(performedAt) + (per.length > 0 ? Math.min(...per) : shortest) * MIN,
  ).toISOString();
}

export interface RetriageRow {
  arrivalId: string;
  token: string;
  zone: Zone | null;
  dueAt: string | null;
  /** Saved on this tablet and not yet accepted by the server. */
  unsent?: boolean;
}

/** Most urgent first; an overdue patient always sits above every on-time one. */
export function sortRetriage<R extends RetriageRow>(
  rows: R[],
  now: number,
): (R & { state: TimerState })[] {
  const time = (r: R) => (r.dueAt ? Date.parse(r.dueAt) : NaN);
  return rows
    .map((r) => ({ ...r, state: timerState(r.dueAt, now) }))
    .sort((a, b) => RANK[a.state] - RANK[b.state] || (time(a) || 0) - (time(b) || 0));
}

/** A triage saved on this tablet, with the due time it sets. */
export interface DeviceDue {
  arrivalId: string;
  token: string;
  zone: Zone | null;
  performedAt: string;
  dueAt: string;
  unsent: boolean;
}

export interface ServerList {
  fetchedAt: number;
  items: Pick<Schemas['RetriageItem'], 'arrivalId' | 'token' | 'zone' | 'nextRetriageDueAt'>[];
}

/**
 * The server lists arrivals due within 5 minutes or overdue. A triage saved here is kept next to it until the server can
 * be trusted to list it: while unsent, while newer than the last fetch, or until a fetch made after it fell due leaves it
 * out (closed, or re-triaged elsewhere). Fail safe: when unsure, the row stays.
 */
export function mergeRetriage(server: ServerList | null, device: DeviceDue[]): RetriageRow[] {
  const rows = new Map<string, RetriageRow>();
  for (const i of server?.items ?? []) {
    if (!i.arrivalId) continue;
    rows.set(i.arrivalId, {
      arrivalId: i.arrivalId,
      token: i.token ?? '',
      zone: i.zone ?? null,
      dueAt: i.nextRetriageDueAt ?? null,
      unsent: false,
    });
  }
  const fetchedAt = server?.fetchedAt ?? -Infinity;
  for (const d of device) {
    const newer = Date.parse(d.performedAt) > fetchedAt;
    const listed = rows.has(d.arrivalId);
    const serverWouldList = Date.parse(d.dueAt) - 5 * MIN <= fetchedAt;
    if (d.unsent || newer || (!listed && !serverWouldList)) {
      rows.set(d.arrivalId, {
        arrivalId: d.arrivalId,
        token: d.token,
        zone: d.zone,
        dueAt: d.dueAt,
        unsent: d.unsent,
      });
    }
  }
  return [...rows.values()];
}
