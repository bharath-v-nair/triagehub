import type { Schemas } from '../../core/api/api';
import { duration } from '../board/duration';

export type HospitalToday = Schemas['HospitalToday'];
export type Now = HospitalToday['now'];
export type WaitFigure = Schemas['WaitFigure'];

const plural = (n: number, one: string, many: string) => `${n} ${n === 1 ? one : many}`;

export interface Headline {
  tone: 'critical' | 'warning' | 'ok';
  title: string;
  detail: string;
}

/** The one thing to act on first: no signs of life, Red waiting too long, anyone too long, late re-triage, then nothing. */
export function headline(now: Now): Headline {
  const over = now.zones.filter((z) => z.overTarget > 0);
  const red = now.red;
  const redTarget = now.zones.find((z) => z.zone === 'red')?.targetMinutes ?? 10;
  const redTitle = `${plural(red.over, 'Red patient has', 'Red patients have')} waited over ${redTarget} min for a doctor`;
  const total = over.reduce((n, z) => n + z.overTarget, 0);
  // A Red by the rules waits in another zone's group, and is already in the Red line.
  const others = total - red.over;
  const othersLate = others > 0 ? `${plural(others, 'other', 'others')} past their target` : '';
  const old = now.openOver24h
    ? `${plural(now.openOver24h, 'record', 'records')} open over 24 h`
    : '';
  const rest = [
    now.retriageOverdue ? `${plural(now.retriageOverdue, 're-triage', 're-triages')} overdue` : '',
    now.waitingForBed
      ? `${plural(now.waitingForBed, 'patient waits', 'patients wait')} for a bed`
      : '',
    old,
  ].filter(Boolean);
  if (now.awaitingDeathConfirmation)
    return {
      tone: 'critical',
      title: `${plural(now.awaitingDeathConfirmation, 'patient', 'patients')} with no signs of life: doctor now`,
      detail: [red.over ? redTitle : '', othersLate, ...rest].filter(Boolean).join(' · '),
    };
  if (red.over)
    return {
      tone: 'critical',
      title: redTitle,
      detail: [
        red.longestWaitMinutes === null ? '' : `Longest wait ${duration(red.longestWaitMinutes)}`,
        red.overByRulesOnly ? `${red.overByRulesOnly} Red by the rules only` : '',
        othersLate,
        ...rest,
      ]
        .filter(Boolean)
        .join(' · '),
    };
  if (total)
    return {
      tone: 'warning',
      title: `${plural(total, 'patient has', 'patients have')} waited past the target`,
      detail: [
        ...over.map(
          (z) => `${z.overTarget} ${z.zone === 'none' ? 'for triage' : zoneName(z.zone)}`,
        ),
        ...rest,
      ].join(' · '),
    };
  if (now.retriageOverdue)
    return {
      tone: 'warning',
      title: rest[0],
      detail: rest.slice(1).join(' · ') || 'Nobody waits past the target for triage or a doctor',
    };
  if (old)
    return {
      tone: 'warning',
      title: `${old}: check if the patient is still here`,
      detail: rest.length > 1 ? rest[0] : 'Nobody else waits past the target',
    };
  return {
    tone: 'ok',
    title: 'Nobody waits past the target',
    detail: rest[0] ?? 'Triage, doctor and re-triage are on time',
  };
}

export const zoneName = (zone: string): string =>
  ({ red: 'Red', yellow: 'Yellow', green: 'Green' })[zone] ?? 'Not triaged';

/** Share of the finished waits that met the target, rounded down so that 100% means all; null when none is finished. */
export function metShare(w: WaitFigure): number | null {
  const done = w.within + w.over;
  return done ? Math.floor((w.within / done) * 100) : null;
}

/** "42 so far, about 6 more than usual": the difference in people, and "as usual" inside the spread that chance alone gives. */
export function againstTypical(a: HospitalToday['arrivals']): string {
  if (a.typicalSoFar === null) return 'No typical day yet: too little history';
  const diff = Math.round(a.soFar - a.typicalSoFar);
  // Arrivals by chance vary by about the square root of their number; two of those is a real difference.
  if (Math.abs(diff) <= 2 * Math.sqrt(Math.max(a.typicalSoFar, 1)))
    return 'About as usual by this time';
  return `${Math.abs(diff)} ${diff > 0 ? 'more' : 'fewer'} than usual by this time`;
}

const DISPOSITIONS: readonly [kind: string, label: string][] = [
  ['admitted_ward', 'Admitted to a ward'],
  ['admitted_icu', 'Admitted to ICU'],
  ['discharged', 'Discharged'],
  ['referred_higher_centre', 'Referred to a higher centre'],
  ['sent_to_op_fast_track', 'Sent to OP'],
  ['lama_dama', 'Left against advice (LAMA)'],
  ['absconded', 'Absconded'],
  ['died_in_ed', 'Died in the ED'],
  ['brought_dead', 'Brought dead'],
];

/** Every kind that occurred, in clinical order; a kind this version does not know is shown by its code, never dropped. */
export function dispositionRows(counts: Record<string, number>) {
  const known = new Set(DISPOSITIONS.map(([k]) => k));
  return [
    ...DISPOSITIONS.map(([kind, label]) => ({ kind, label, count: counts[kind] ?? 0 })),
    ...Object.keys(counts)
      .filter((k) => !known.has(k))
      .map((k) => ({ kind: k, label: k, count: counts[k] })),
  ].filter((r) => r.count > 0);
}

/** Bars for the hours that have come (the last one is still running), a few lines to read them by, and the step line of a typical day, on one scale. */
export function hourChart(
  hours: HospitalToday['arrivals']['hours'],
  width: number,
  height: number,
) {
  const max = Math.max(4, ...hours.map((h) => Math.max(h.count ?? 0, h.typical ?? 0)));
  const step = width / hours.length;
  const y = (v: number) => Math.round((height - (v / max) * height) * 10) / 10;
  const every = [1, 2, 5, 10, 20, 50].find((s) => max / s <= 3) ?? 100;
  const running = Math.max(...hours.filter((h) => h.count !== null).map((h) => h.hour));
  return {
    running,
    ticks: Array.from({ length: Math.floor(max / every) }, (_, i) => (i + 1) * every).map(
      (value) => ({ value, y: y(value) }),
    ),
    bars: hours
      .filter((h) => h.count !== null)
      .map((h) => ({
        hour: h.hour,
        x: Math.round((h.hour * step + step * 0.15) * 10) / 10,
        y: y(h.count!),
        w: Math.round(step * 0.7 * 10) / 10,
        h: Math.round((height - y(h.count!)) * 10) / 10,
      })),
    typical: hours.every((h) => h.typical !== null)
      ? hours
          .map(
            (h, i) =>
              `${i ? 'L' : 'M'}${i * step} ${y(h.typical!)}L${(i + 1) * step} ${y(h.typical!)}`,
          )
          .join('')
      : null,
  };
}
