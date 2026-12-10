import { triagedByLabel } from '../../core/session/roles';
import type { Schemas } from '../../core/api/api';
import type { StatusItem } from '../kit/status-chip';
import { type TimerState, timerState } from '../triage/retriage';
import { zoneWord } from '../../ui/zone-chip';
import { alertText } from './labels';
import { DISPOSITIONS } from './doctor-command';
import { duration, tokenDay } from './duration';

export type BoardItem = Schemas['BoardItem'];
export type GroupZone = 'none' | 'red' | 'yellow' | 'green';
export type ZoneFilter = 'all' | GroupZone;

export interface BoardRow {
  arrivalId: string;
  token: string;
  /** The arrival's IST date ("13 Nov") when it is not today: tokens restart every day (ADR 0024 §4); else null. */
  tokenDay?: string | null;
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
  /** A TriageAlert (more urgent / mismatch / rule version / …) is open for this arrival since its last triage. */
  alert: boolean;
  alertReasons: string[];
  /** The rules' zone when the alert says it is more urgent than the zone given (ADR 0019 §5); else null. */
  rulesZone: string | null;
  /** The zone a nurse chose when they lowered Red (ADR 0023); the row stays Red until a doctor reviews it. */
  nurseZone?: string | null;
  /** waiting, in_treatment, or awaiting_death_confirmation ("no signs of life · doctor now"). */
  status: string;
  noSignsOfLife: boolean;
  /** "With" (ADR 0019 §3, ADR 0020 §3): the doctor who has taken the patient. */
  doctorId: string | null;
  /** A doctor has the patient: the wait for a doctor has stopped. */
  seen: boolean;
  /** The latest triage's author and the role they triaged in (ADR 0022); null before the first triage. */
  triagedByName?: string | null;
  triagedByRole?: string | null;
  /**
   * The doctor's decision while the patient is still in the ED (ADR 0025 §7): admitted (waiting for a bed), the decision's
   * words ("Discharged"; null when this app does not know the kind), and when it was made. Null before the decision.
   */
  decision?: {
    admitted: boolean;
    /** Died in ED or brought dead: the body is still in the ED (ADR 0025 §5). */
    death: boolean;
    /** The full words ("Referred to higher centre") and the chip's ("Referred"); null for a kind this app does not know. */
    word: string | null;
    short: string | null;
    at: string;
    /** The deciding doctor's name, for "Reported by Dr X" (ADR 0027 §6); null when the site cannot name them. */
    by?: string | null;
  } | null;
  /** The MLC badge (ADR 0027 §5): possible ("MLC?") or confirmed ("MLC"); null when never raised or cleared. */
  mlc?: 'possible' | 'confirmed' | null;
  /** Unanswered calls since the patient was last known to be here (ADR 0026); 0 when never called. */
  calls?: number;
  /** 3 unanswered calls: a nurse checks the hall, then confirms left or still here. The zone and timer stay as they are. */
  presumedLeft?: boolean;
}

/** What the board needs of a triage alert: a Set of ids (alert, no detail) or the feed's alerts by arrival. */
export type AlertsIn =
  | ReadonlySet<string>
  | ReadonlyMap<
      string,
      { reasons: string[]; serverZone?: string | null; confirmedZone?: string | null }
    >;

const MIN = 60_000;
const URGENCY: Record<TimerState, number> = { critical: 0, overdue: 1, due_soon: 2, on_time: 3 };
export const KNOWN_ZONES = ['red', 'yellow', 'green', 'black'];
const ZONE_RANK: Record<string, number> = { red: 1, yellow: 2, green: 3 };
/** Doctor-wait targets per zone in minutes, provisional until the trial protocol sets them (ADR 0019 §2). */
export const TARGET_MIN: Record<'red' | 'yellow' | 'green', number> = {
  red: 10,
  yellow: 30,
  green: 120,
};
/**
 * Door to triage (ADR 0024 §3): the G.O. sets no target, so the Red doctor-wait target is used (fail safe) until the
 * trial protocol sets one. Past it an untriaged patient needs action.
 */
export const TRIAGE_TARGET_MIN = 10;
/** Open longer than this since arrival with no disposition: "check: still here?" (ADR 0024 §1). */
export const STUCK_AFTER_MIN = 24 * 60;
export const GROUPS: GroupZone[] = ['none', 'red', 'yellow', 'green'];

/** Red, Yellow, Green are their own group; anything else (none, unknown, Black) goes with Not triaged, never Green. */
export const groupOf = (z: string | null): GroupZone =>
  z === 'red' || z === 'yellow' || z === 'green' ? z : 'none';

/** The more urgent of two timer states; anything unknown is critical. */
function worst(a: TimerState, b: unknown): TimerState {
  const s = typeof b === 'string' && b in URGENCY ? (b as TimerState) : 'critical';
  return URGENCY[s] < URGENCY[a] ? s : a;
}

/**
 * The zone a nurse chose when they lowered Red (ADR 0023): the board keeps Red until a doctor triages again. Null when
 * the triage's board zone is the zone it confirmed.
 */
export function nurseLoweredRed(t: {
  confirmedZone?: string | null;
  boardZone?: string | null;
  validationFlags?: readonly string[] | null;
}): string | null {
  const lowered =
    t.validationFlags?.includes('red_lowered_without_doctor') ||
    (!!t.boardZone && t.boardZone !== t.confirmedZone);
  return lowered ? (t.confirmedZone ?? null) : null;
}

/** The rules' zone when it is more urgent than the zone given; null otherwise. */
export function moreUrgentRules(zone: string | null, serverZone: string | null | undefined) {
  const s = serverZone && ZONE_RANK[serverZone];
  if (!s) return null;
  const z = (zone && ZONE_RANK[zone]) || Infinity;
  return s < z ? serverZone! : null;
}

/**
 * Board rows with timers worked out on the workstation from server times (LLD §4.3): the wait from `arrivedAt`, the
 * re-triage state from the due time when the re-triage list has it. Fail safe: the row never shows a timer less
 * urgent than the server's, and a missing state is critical.
 */
export function boardRows(
  items: BoardItem[],
  due: Pick<Schemas['RetriageItem'], 'arrivalId' | 'nextRetriageDueAt'>[],
  alerts: AlertsIn,
  now: number,
): BoardRow[] {
  const dueBy = new Map(due.map((d) => [d.arrivalId, d.nextRetriageDueAt ?? null]));
  return items
    .filter((i) => !!i.arrivalId)
    .map((i) => {
      const id = i.arrivalId!;
      const dueAt = dueBy.get(id) ?? i.nextRetriageDueAt ?? null;
      const local: TimerState = dueAt ? timerState(dueAt, now) : 'on_time';
      const arrived = i.arrivedAt ? Date.parse(i.arrivedAt) : NaN;
      const info = alerts instanceof Map ? alerts.get(id) : undefined;
      const zone = i.zone ?? null;
      const stage = i.stage ?? 'registered';
      const status = i.status ?? 'waiting';
      const doctorId = i.responsibleDoctorId ?? null;
      return {
        arrivalId: id,
        token: i.token ?? '',
        tokenDay: tokenDay(i.arrivedAt ?? '', now),
        name: i.displayName ?? '',
        ageYears: i.ageYears ?? null,
        sex: i.sex ?? '',
        complaint: i.mainComplaint ?? null,
        zone,
        arrivedAt: i.arrivedAt ?? '',
        waitingMin: Number.isNaN(arrived)
          ? (i.waitingMinutes ?? 0)
          : Math.max(0, Math.floor((now - arrived) / MIN)),
        stage,
        timer: worst(local, i.timerState),
        dueAt,
        alert: alerts.has(id),
        alertReasons: info?.reasons ?? [],
        rulesZone: moreUrgentRules(zone, info?.serverZone),
        nurseZone: info?.reasons.includes('red_lowered_without_doctor')
          ? (info.confirmedZone ?? null)
          : null,
        status,
        noSignsOfLife: status === 'awaiting_death_confirmation',
        doctorId,
        // A treatment entry sets first doctor contact alone (no doctor named): still seen (ADR 0026 refuses LWBS for it).
        seen:
          !!doctorId ||
          !!i.firstDoctorAt ||
          stage === 'seen' ||
          status === 'in_treatment' ||
          status === 'decided',
        triagedByName: i.triagedByName ?? null,
        triagedByRole: i.triagedByRole ?? null,
        decision: i.decision
          ? withBy(decisionOf(i.decision.kind ?? '', i.decision.at ?? ''), i.decision.doctorName)
          : null,
        mlc: i.mlc ?? null,
        calls: i.calls ?? 0,
        presumedLeft: !!i.presumedLeft,
      };
    });
}

/** The chip's word for a decision that is not an admission: short enough that the time is never clipped. */
const DECISION_SHORT: Record<string, string> = {
  discharged: 'Discharged',
  referred_higher_centre: 'Referred',
  lama_dama: 'LAMA/DAMA',
  absconded: 'Absconded',
  sent_to_op_fast_track: 'To OP',
};

/** A decision's row form: admitted (any admitted_* kind) waits for a bed; an unknown kind keeps no words but still shows. */
export const decisionOf = (kind: string, at: string): NonNullable<BoardRow['decision']> => {
  const known = DISPOSITIONS.find((d) => d.kind === kind);
  return {
    admitted: kind.startsWith('admitted'),
    death: !!known?.death,
    word: known?.label ?? null,
    short: DECISION_SHORT[kind] ?? null,
    at,
  };
};

const withBy = (d: NonNullable<BoardRow['decision']>, by: string | null | undefined) =>
  by ? { ...d, by } : d;

/** Decided, not yet left the ED (ADR 0025 §7): the status says so, or a decision is known. */
export const isDecided = (r: Pick<BoardRow, 'status' | 'decision'>) =>
  r.status === 'decided' || !!r.decision;

// ---------- the one sort, flag and wait function of every board view (ADR 0019 §2) ----------

export type WaitLevel = 'ok' | 'due' | 'over' | 'critical' | 'seen' | 'none';
export interface Wait {
  level: WaitLevel;
  min: number;
  target: number | null;
  /** How far the bar fills to the target, 0–1. */
  ratio: number;
  over: number;
  /** The rules' zone the wait is measured against, when more urgent than the zone given. */
  against: string | null;
  /** Not triaged yet: the wait is for triage, against the triage target (ADR 0024 §3), not for a doctor. */
  triage: boolean;
}
type WaitIn = Pick<BoardRow, 'zone' | 'rulesZone' | 'waitingMin' | 'seen' | 'noSignsOfLife'>;

/**
 * Wait for a doctor: near at 75% of the zone's target, over past it, critical past twice it. Fail safe: when the rules
 * say more urgent than the zone given, against the rules' target; no signs of life is always critical.
 */
export function waitState(r: WaitIn): Wait {
  const base = { min: r.waitingMin, target: null, ratio: 0, over: 0, against: null, triage: false };
  if (r.noSignsOfLife) return { ...base, level: 'critical' };
  if (r.seen) return { ...base, level: 'seen' };
  const zone = r.rulesZone ?? r.zone;
  const triage = zone === null;
  const t = triage
    ? TRIAGE_TARGET_MIN
    : zone === 'red' || zone === 'yellow' || zone === 'green'
      ? TARGET_MIN[zone]
      : null;
  if (!t) return { ...base, level: 'none' };
  const w = r.waitingMin;
  const level: WaitLevel = w > 2 * t ? 'critical' : w > t ? 'over' : w >= 0.75 * t ? 'due' : 'ok';
  return {
    ...base,
    level,
    target: t,
    ratio: Math.min(w / t, 1),
    over: Math.max(0, w - t),
    against: r.rulesZone,
    triage,
  };
}

export const late = (r: WaitIn) => ['over', 'critical'].includes(waitState(r).level);
const unknownZone = (r: BoardRow) => r.zone !== null && !KNOWN_ZONES.includes(r.zone);
const redNotSeen = (r: BoardRow) => (r.zone === 'red' || r.rulesZone === 'red') && !r.seen;

/**
 * How urgent a row's need is, for choosing who stays on a screen that cannot hold everyone: 0 critical (no signs of life,
 * critical timer or wait, Red not seen, rules more urgent, unknown zone), 1 late, 2 due soon, 3 quiet. Fail safe: an unknown
 * timer state is already "critical" (boardRows).
 */
export function urgency(r: BoardRow): 0 | 1 | 2 | 3 {
  if (
    r.noSignsOfLife ||
    r.alert ||
    redNotSeen(r) ||
    unknownZone(r) ||
    r.timer === 'critical' ||
    waitState(r).level === 'critical'
  )
    return 0;
  if (r.timer === 'overdue' || late(r)) return 1;
  if (r.timer !== 'on_time') return 2;
  return 3;
}

/** Anything someone must act on: never hidden behind "+N more", and counted when a filter leaves it out. */
export function hasAlert(r: BoardRow): boolean {
  return (
    r.noSignsOfLife ||
    r.alert ||
    redNotSeen(r) ||
    unknownZone(r) ||
    late(r) ||
    r.timer !== 'on_time'
  );
}

/** Within a zone: rules more urgent first (ADR 0019 §5), then not seen by longest wait, then seen. */
export function sortZone<R extends BoardRow>(rows: R[]): R[] {
  return [...rows].sort(
    (a, b) =>
      Number(!!b.rulesZone) - Number(!!a.rulesZone) ||
      Number(a.seen) - Number(b.seen) ||
      b.waitingMin - a.waitingMin,
  );
}

export interface ZoneGroup<R extends BoardRow = BoardRow> {
  zone: GroupZone;
  rows: R[];
  /** Rows over the target. */
  late: number;
  target: number | null;
}

/** Not triaged, Red, Yellow, Green, every group present; "no signs of life" is pinned above instead (ADR 0019 §12). */
export function zoneGroups<R extends BoardRow>(rows: R[]): ZoneGroup<R>[] {
  const open = rows.filter((r) => !r.noSignsOfLife);
  return GROUPS.map((zone) => {
    const inIt = sortZone(open.filter((r) => groupOf(r.zone) === zone));
    return {
      zone,
      rows: inIt,
      late: inIt.filter(late).length,
      target: zone === 'none' ? TRIAGE_TARGET_MIN : TARGET_MIN[zone],
    };
  });
}

export function inGroup<R extends BoardRow>(rows: R[], filter: ZoneFilter): R[] {
  return filter === 'all' ? rows : rows.filter((r) => groupOf(r.zone) === filter);
}

export type NeedKind = 'no_signs_of_life' | 'rules' | 'alert' | 'red' | 'unknown_zone';
export interface Need<R extends BoardRow = BoardRow> {
  row: R;
  kind: NeedKind;
}

/**
 * "Needs doctor now", above both views and never filtered: no signs of life, then rules more urgent than the zone
 * given, other triage alerts, Red not seen (longest wait first), unknown zones. Each patient once, by the first kind.
 */
export function needs<R extends BoardRow>(rows: R[]): Need<R>[] {
  const byWait = [...rows].sort((a, b) => b.waitingMin - a.waitingMin);
  const out: Need<R>[] = [];
  const taken = new Set<string>();
  const add = (kind: NeedKind, test: (r: R) => boolean) => {
    for (const row of byWait)
      if (!taken.has(row.arrivalId) && test(row)) {
        taken.add(row.arrivalId);
        out.push({ row, kind });
      }
  };
  add('no_signs_of_life', (r) => r.noSignsOfLife);
  add('rules', (r) => !!r.rulesZone || !!r.nurseZone);
  add('alert', (r) => r.alert);
  add('red', redNotSeen);
  add('unknown_zone', unknownZone);
  return out;
}

/** The columns view's "+N more": quiet cards hide from the bottom up; a card that needs action never hides. */
export function fitColumn<R extends BoardRow>(
  rows: R[],
  capacity: number,
): { shown: R[]; hidden: R[] } {
  if (rows.length <= capacity) return { shown: rows, hidden: [] };
  const hide = new Set<R>();
  const quiet = rows.filter((r) => !hasAlert(r)).reverse();
  for (const r of quiet) {
    if (rows.length - hide.size <= capacity) break;
    hide.add(r);
  }
  return { shown: rows.filter((r) => !hide.has(r)), hidden: rows.filter((r) => hide.has(r)) };
}

/** Re-triage text only when it needs action (ADR 0019 §2, §7); "triage" before the first one. */
export function retriageNote(
  r: Pick<BoardRow, 'zone' | 'timer' | 'dueAt'>,
  now: number,
): { state: 'due-soon' | 'overdue' | 'critical'; text: string } | null {
  if (r.timer === 'on_time') return null;
  const what = r.zone ? 're-triage' : 'triage';
  const min = r.dueAt ? Math.round((Date.parse(r.dueAt) - now) / MIN) : null;
  const ago = min === null || Number.isNaN(min) ? '' : ` ${duration(Math.abs(min))}`;
  if (r.timer === 'due_soon')
    return { state: 'due-soon', text: ago ? `${what} in${ago}` : `${what} due soon` };
  if (r.timer === 'overdue') return { state: 'overdue', text: `${what} overdue${ago}` };
  return { state: 'critical', text: `critical · ${what} overdue${ago}` };
}

/**
 * A row's status chip (board feedback, 10 Nov): every item that needs someone, most urgent first, each with two or three
 * words for the chip and the whole sentence for the tooltip. "Critical" is said once, in the sentence; the chip's solid
 * violet carries it on screen. Empty while nothing needs action. Fail safe: an unknown timer state is already critical
 * (`boardRows`), and a rules zone more urgent than the zone given always comes first.
 */
export function rowStatus(r: BoardRow, now: number): StatusItem[] {
  const out: [rank: number, item: StatusItem][] = [];
  const add = (rank: number, s: StatusItem) => out.push([rank, s]);
  if (r.noSignsOfLife)
    return [
      {
        tone: 'critical',
        icon: 'alert',
        short: 'No signs of life',
        full: 'No signs of life on arrival: resuscitate or confirm death now.',
      },
    ];
  if (r.rulesZone)
    add(0, {
      tone: 'critical',
      icon: 'arrowUp',
      short: `Rules: ${zoneWord(r.rulesZone)}`,
      full: `Triaged ${zoneWord(r.zone)}; the rules say ${zoneWord(r.rulesZone)}. Review the zone.`,
    });
  else if (r.nurseZone)
    add(0, {
      tone: 'critical',
      icon: 'alert',
      short: `Nurse chose ${zoneWord(r.nurseZone)}`,
      full: `Nurse chose ${zoneWord(r.nurseZone)}; the rules say Red. Only a doctor can lower Red: review the zone.`,
    });
  else if (r.alert)
    add(1, {
      tone: 'late',
      icon: 'alert',
      short: 'Check triage',
      full: `${alertText(r.alertReasons)}.`,
    });
  if (unknownZone(r))
    add(1, {
      tone: 'late',
      icon: 'alert',
      short: 'Check zone',
      full: 'This workstation does not know the zone. Check it.',
    });

  const w = waitState(r);
  const zone = zoneWord(w.against ?? r.zone);
  const waited = `Waiting ${duration(w.min)} for a doctor`;
  if (w.triage && (w.level === 'critical' || w.level === 'over'))
    add(w.level === 'critical' ? 2 : 4, {
      tone: w.level === 'critical' ? 'critical' : 'late',
      icon: 'timer',
      short: `Triage overdue ${duration(w.over)}`,
      full: `${w.level === 'critical' ? 'Critical: ' : ''}Not triaged after ${duration(w.min)}; the triage target is ${w.target} min.`,
    });
  else if (w.triage && w.level === 'due')
    add(8, {
      tone: 'soon',
      icon: 'timer',
      short: `Triage in ${duration(w.target! - w.min)}`,
      full: `Waiting ${duration(w.min)} for triage; the triage target is ${w.target} min.`,
    });
  else if (w.level === 'critical' || w.level === 'over')
    add(w.level === 'critical' ? 2 : 4, {
      tone: w.level === 'critical' ? 'critical' : 'late',
      icon: 'timer',
      short: `${duration(w.over)} over`,
      full: `${w.level === 'critical' ? 'Critical: ' : ''}${waited}, ${duration(w.over)} over the ${zone} target (${w.target} min).`,
    });
  else if (w.level === 'due')
    add(8, {
      tone: 'soon',
      icon: 'timer',
      short: `${duration(w.target! - w.min)} to target`,
      full: `${waited}; the ${zone} target is ${w.target} min.`,
    });

  if (r.timer !== 'on_time') {
    const what = r.zone ? 'Re-triage' : 'Triage';
    const min = r.dueAt ? Math.round((Date.parse(r.dueAt) - now) / MIN) : NaN;
    // Minutes only when they agree with the state: the server may call it overdue before this clock does.
    const due = r.timer === 'due_soon';
    const n =
      Number.isNaN(min) || min === 0 || (due ? min < 0 : min > 0) ? '' : duration(Math.abs(min));
    // Fail safe: any state other than due soon or plain overdue (critical, or one this app does not know) is critical.
    const critical = !due && r.timer !== 'overdue';
    // The due minute itself: "due now" while due soon, never "in 0 min"; when the server already says overdue, plain
    // "overdue", never "0 min late" nor the softer "due now" (workflow defect D1).
    if (due && min === 0)
      add(7, { tone: 'soon', icon: 'clock', short: `${what} due now`, full: `${what} due now.` });
    else if (due)
      add(7, {
        tone: 'soon',
        icon: 'clock',
        short: n ? `${what} in ${n}` : `${what} soon`,
        full: n ? `${what} due in ${n}.` : `${what} due soon.`,
      });
    else
      add(critical ? 3 : 5, {
        tone: critical ? 'critical' : 'late',
        icon: 'alert',
        short: n ? `${what} ${n} late` : `${what} overdue`,
        full: critical
          ? `Critical: ${what.toLowerCase()} overdue${n ? ` by ${n}` : ''}.`
          : `${what} overdue${n ? ` by ${n}` : ''}.`,
      });
  }
  if (redNotSeen(r) && !out.some(([, s]) => s.icon === 'timer' && s.tone !== 'soon'))
    add(6, {
      tone: 'critical',
      icon: 'stethoscope',
      short: 'Not seen',
      full: 'Red: no doctor has seen this patient yet.',
    });

  // Calls (ADR 0026): after 3 a nurse must check the hall (late, never critical: it needs a nurse, not a doctor). The
  // zone and timers above are unchanged; a presumed-left patient stays exactly where they were.
  if (r.presumedLeft)
    add(6, {
      tone: 'late',
      icon: 'call',
      short: 'Presumed left',
      full: `Called ${r.calls ?? 3} times, no answer. Check the waiting area, then confirm left or still here.`,
    });
  else if ((r.calls ?? 0) > 0)
    add(9, {
      tone: 'note',
      icon: 'call',
      short: `Called ${r.calls}×`,
      full: `Called ${r.calls} ${r.calls === 1 ? 'time' : 'times'}, no answer yet.`,
    });

  // Decided, not yet left the ED (ADR 0025 §7): a quiet note, last; the timers above keep running and lead.
  if (isDecided(r)) {
    const d = r.decision ?? null;
    const since = d?.at ? Date.parse(d.at) : NaN;
    const n = Number.isNaN(since) ? '' : duration(Math.max(0, (now - since) / MIN));
    const ago = n ? ` ${n} ago` : '';
    if (d?.death)
      add(9, {
        tone: 'note',
        icon: 'clock',
        short: `Body in ED${n ? ` ${n}` : ''}`,
        full: `${d.word ?? 'Death'}${ago}. Record Left ED when the body is moved.`,
      });
    else if (d?.admitted)
      add(9, {
        tone: 'note',
        icon: 'bed',
        short: `Waiting for bed${n ? ` ${n}` : ''}`,
        full: `${d.word ?? 'Admitted'}${ago}; waiting for a bed. Record Left ED when the patient goes to the ward.`,
      });
    else
      add(9, {
        tone: 'note',
        icon: 'clock',
        short: `${d?.short ?? 'Decided'} · not left${n ? ` ${n}` : ''}`,
        full: `${d?.word ?? 'Decided'}${ago}; the patient has not left the ED yet. Record Left ED when they go.`,
      });
  }

  // Fail safe: the most urgent tone leads whatever its rank, so adding an item never makes the chip look calmer.
  return out
    .sort((a, b) => TONE_RANK[a[1].tone] - TONE_RANK[b[1].tone] || a[0] - b[0])
    .map(([, s]) => s);
}

const TONE_RANK: Record<StatusItem['tone'], number> = { critical: 0, late: 1, soon: 2, note: 3 };

/** Needs a doctor or nurse now: the row's chip pulses (never under reduced motion). */
export const actNow = (r: BoardRow, status: readonly StatusItem[]) =>
  r.noSignsOfLife || !!r.rulesZone || redNotSeen(r) || status.some((s) => s.tone === 'critical');

/** "Dr Priya V" → "PV", for the "With" avatar. */
export const initials = (name: string) =>
  name
    .replace(/^Dr\.?\s+/i, '')
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((p) => p[0]!.toUpperCase())
    .join('');

/** "Dr Joseph Varghese" → "Dr J Varghese": the "With" name on cards and narrow boards, never just initials. */
export function shortDoctor(name: string): string {
  const parts = name
    .replace(/^Dr\.?\s+/i, '')
    .split(/\s+/)
    .filter(Boolean);
  if (parts.length === 0) return '';
  const last = parts.at(-1)!;
  return parts.length === 1 ? `Dr ${last}` : `Dr ${parts[0]![0]!.toUpperCase()} ${last}`;
}

/**
 * Who triaged, for the row (ADR 0022): "by Nurse Asha R" / "by Dr Anil K" on the row, "Triaged by …" as the sentence
 * (the row's words are inside it: label in name). A name the site cannot give still says the role ("by a nurse");
 * null before the first triage.
 */
export function triagedByChip(r: Pick<BoardRow, 'triagedByName' | 'triagedByRole'>) {
  const full = triagedByLabel(r.triagedByName, r.triagedByRole);
  if (!full) return null;
  // triagedByLabel always starts "Triaged by …"; the row shows the rest.
  return { short: full.startsWith('Triaged ') ? full.slice('Triaged '.length) : full, full };
}

// ---------- open over 24 h, and old tokens (ADR 0024) ----------

/** Red on screen: the zone, the rules, or a nurse's lowering of Red (ADR 0023) says Red. */
const redLike = (r: BoardRow) => r.zone === 'red' || r.rulesZone === 'red' || !!r.nurseZone;
const openOverDay = (r: BoardRow) =>
  !!r.arrivedAt && !Number.isNaN(Date.parse(r.arrivedAt)) && r.waitingMin > STUCK_AFTER_MIN;

/**
 * Open over 24 h with no disposition: "check: still here?", set aside from the zone groups and the TV's tiles (ADR 0024
 * §1). Fail safe: never a Red or "no signs of life" arrival, and never one whose arrival time is unknown. Never a decided
 * one either (ADR 0025 §7): a patient waiting for a bed is known, not "still here?".
 */
export const stuck = (r: BoardRow) =>
  openOverDay(r) && !redLike(r) && !r.noSignsOfLife && !isDecided(r);

/**
 * "Mark left" in the over-24-h group (ADR 0026 §6): a set-aside row no doctor has seen. A seen one is the doctor's to
 * record (absconded or LAMA), so it gets no button; the server refuses it the same way.
 */
export const canMarkLeft = (r: BoardRow) => stuck(r) && !r.seen;

/** The label of an arrival open over 24 h that stays on screen (a Red): "open 26 d · check"; else null. */
export const openLong = (r: BoardRow): string | null =>
  openOverDay(r) && !isDecided(r) ? `open ${duration(r.waitingMin)} · check` : null;

/**
 * A body still in the ED (ADR 0027 §8): Black after a doctor's decision, not yet Left ED. Only a doctor's death decision
 * sets Black (ADR 0015 B10), so Black and decided is a recorded death; the TV, which gets no decision kind, reads it the same
 * way. Fail safe: the desk's "no signs of life" flag, or Black with no decision, never moves a row.
 */
export const deceased = (r: Pick<BoardRow, 'zone' | 'status' | 'decision'>) =>
  r.zone === 'black' && isDecided(r);

/**
 * The rows the board shows, in their order; the ones set aside as open over 24 h, oldest first; and the dead, in their own
 * group at the bottom with no timer and no alerts until Left ED (ADR 0027 §8), earliest death first.
 */
export function splitStuck<R extends BoardRow>(
  rows: R[],
): { current: R[]; stuck: R[]; deceased: R[] } {
  const living = rows.filter((r) => !deceased(r));
  return {
    current: living.filter((r) => !stuck(r)),
    stuck: living.filter(stuck).sort((a, b) => b.waitingMin - a.waitingMin),
    deceased: rows
      .filter(deceased)
      .sort((a, b) => (a.decision?.at ?? '').localeCompare(b.decision?.at ?? '')),
  };
}

/** A death row's line (ADR 0027 §6): the app records and reminds; the paper death register is the legal record. */
export const deceasedLine = (r: Pick<BoardRow, 'decision'>) =>
  `${r.decision?.by ? `Reported by ${r.decision.by}` : 'Doctor not named'} · confirm in the death register`;

/** The MLC badge on a row (ADR 0027 §5); null when never raised or cleared. */
export function mlcBadge(r: Pick<BoardRow, 'mlc'>): { short: string; full: string } | null {
  if (r.mlc === 'possible') return { short: 'MLC?', full: 'Possible medico-legal case' };
  if (r.mlc === 'confirmed') return { short: 'MLC', full: 'Medico-legal case (confirmed)' };
  return null;
}

/** The token as shown: "101", or "101 · 13 Nov" for an earlier day's token (ADR 0024 §4). */
export const tokenText = (r: Pick<BoardRow, 'token' | 'tokenDay'>) =>
  r.tokenDay ? `${r.token} · ${r.tokenDay}` : r.token;
