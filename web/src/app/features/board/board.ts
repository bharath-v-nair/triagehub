import type { Schemas } from '../../core/api/api';
import { type TimerState, timerState } from '../triage/retriage';

export type BoardItem = Schemas['BoardItem'];
export type ZoneFilter = 'all' | 'red' | 'yellow' | 'green' | 'none';

export interface BoardRow {
  arrivalId: string;
  token: string;
  name: string;
  ageYears: number | null;
  sex: string;
  complaint: string | null;
  /** The server's zone, shown as given (the client never computes or lowers a zone). */
  zone: string | null;
  arrivedAt: string;
  waitingMin: number;
  stage: string;
  timer: TimerState;
  dueAt: string | null;
  /** A TriageAlert (more urgent / mismatch) arrived for this arrival since its last triage. */
  alert: boolean;
  /** waiting, in_treatment, or awaiting_death_confirmation ("no signs of life · doctor now"). */
  status: string;
}

const MIN = 60_000;
const URGENCY: Record<TimerState, number> = { critical: 0, overdue: 1, due_soon: 2, on_time: 3 };
export const KNOWN_ZONES = ['red', 'yellow', 'green', 'black'];
/** Not triaged (or a zone this client does not know) first, then Red, Yellow, Green (S5 mockup order). */
const ZONE_RANK: Record<string, number> = { red: 1, yellow: 2, green: 3, black: 4 };
const zoneRank = (z: string | null) => (z && ZONE_RANK[z]) || 0;

/** The more urgent of two timer states; anything unknown is critical. */
function worst(a: TimerState, b: unknown): TimerState {
  const s = typeof b === 'string' && b in URGENCY ? (b as TimerState) : 'critical';
  return URGENCY[s] < URGENCY[a] ? s : a;
}

/**
 * Board rows with timers worked out on the workstation from server times (LLD §4.3): the wait from `arrivedAt`, the
 * re-triage state from the due time when the re-triage list has it. Fail safe: the row never shows a timer less
 * urgent than the server's, and a missing state is critical.
 */
export function boardRows(
  items: BoardItem[],
  due: Pick<Schemas['RetriageItem'], 'arrivalId' | 'nextRetriageDueAt'>[],
  alerts: ReadonlySet<string>,
  now: number,
): BoardRow[] {
  const dueBy = new Map(due.map((d) => [d.arrivalId, d.nextRetriageDueAt ?? null]));
  return items
    .filter((i) => !!i.arrivalId)
    .map((i) => {
      const dueAt = dueBy.get(i.arrivalId!) ?? i.nextRetriageDueAt ?? null;
      const local: TimerState = dueAt ? timerState(dueAt, now) : 'on_time';
      const arrived = i.arrivedAt ? Date.parse(i.arrivedAt) : NaN;
      return {
        arrivalId: i.arrivalId!,
        token: i.token ?? '',
        name: i.displayName ?? '',
        ageYears: i.ageYears ?? null,
        sex: i.sex ?? '',
        complaint: i.mainComplaint ?? null,
        zone: i.zone ?? null,
        arrivedAt: i.arrivedAt ?? '',
        waitingMin: Number.isNaN(arrived)
          ? (i.waitingMinutes ?? 0)
          : Math.max(0, Math.floor((now - arrived) / MIN)),
        stage: i.stage ?? 'registered',
        timer: worst(local, i.timerState),
        dueAt,
        alert: alerts.has(i.arrivalId!),
        status: i.status ?? 'waiting',
      };
    });
}

export function sortBoard<R extends BoardRow>(rows: R[]): R[] {
  return [...rows].sort(
    (a, b) => zoneRank(a.zone) - zoneRank(b.zone) || b.waitingMin - a.waitingMin,
  );
}

/** Pinned "Needs attention" band: shown whatever the zone filter (clinical safety: never filtered out of view). */
export function attention<R extends BoardRow>(rows: R[]): R[] {
  return sortBoard(
    rows.filter(
      (r) =>
        (r.zone === 'red' && r.stage !== 'seen') ||
        r.timer === 'overdue' ||
        r.timer === 'critical' ||
        r.alert ||
        (r.zone !== null && !KNOWN_ZONES.includes(r.zone)),
    ),
  );
}

export function inZone<R extends BoardRow>(rows: R[], filter: ZoneFilter): R[] {
  if (filter === 'all') return rows;
  return rows.filter((r) => (filter === 'none' ? r.zone === null : r.zone === filter));
}
