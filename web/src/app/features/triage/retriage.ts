import type { Schemas } from '../../core/api/api';

export type TimerState = 'on_time' | 'due_soon' | 'overdue' | 'critical';
export type Zone = Schemas['Zone'];
type Intervals = Schemas['RuleVersion']['retriageMinutes'];

const MIN = 60_000;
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
