import type { Schemas } from '../../core/api/api';

export type StudyResults = Schemas['StudyResults'];
export type Results = StudyResults['results'];
export type Method = StudyResults['method'];
export type EventShare = Schemas['EventShare'];

/** A row of a figure of ratios: the point and its interval, or the point alone for a check that gives none. */
export interface RatioRow {
  title: string;
  note: string;
  ratio: number;
  low: number | null;
  high: number | null;
  p: number;
}

/** The ratio axis is logarithmic, so that half the time and double the time are equally far from "no difference". */
export const TICKS = [0.4, 0.5, 0.7, 1];
/** Both ends of the axis: the usual range, or wider when an interval needs it. */
export type Axis = readonly [from: number, to: number];
export const axisOf = (rows: readonly RatioRow[]): Axis => [
  Math.min(0.33, ...rows.map((r) => 0.95 * (r.low ?? r.ratio))),
  Math.max(1.12, ...rows.map((r) => 1.05 * (r.high ?? r.ratio))),
];
export const position = (ratio: number, [from, to]: Axis): number =>
  (100 * Math.log(ratio / from)) / Math.log(to / from);

export const count = (n: number): string => n.toLocaleString('en-IN');
export const fixed = (ratio: number): string => ratio.toFixed(3);
/** The file rounds p to four digits: zero there means very small, not impossible. */
export const pText = (p: number): string => (p < 0.0001 ? '<0.0001' : p.toFixed(4));
export const interval = (low: number, high: number): string => `${fixed(low)} to ${fixed(high)}`;
const signed = (n: number): string => `${n > 0 ? '+' : n < 0 ? '−' : ''}${Math.abs(n).toFixed(1)}`;

/** "56.5%": how much shorter a time is, from its ratio. */
const shorter = (ratio: number): string => `${(100 * (1 - ratio)).toFixed(1)}%`;

export function headline({ ratio, low, high }: Results['main']): string {
  if (high < 1)
    return `Triage came ${shorter(ratio)} sooner with TriageHub (95% interval ${shorter(high)} to ${shorter(low)}).`;
  if (low > 1)
    return `Triage came later with TriageHub: ${fixed(ratio)} times as long (95% interval ${interval(low, high)}).`;
  return 'The data does not show a clear difference in the time to triage.';
}

/** S3 to S5 leave visits out. When there were none, the check repeats the main result and proves nothing. */
const LEAVES_OUT = new Set(['S3', 'S4', 'S5']);

export function checks(r: Results): RatioRow[] {
  const note = (s: Results['sensitivity'][number]): string =>
    s.orders
      ? `${count(s.orders)} orders of the hospitals; assumes a random order`
      : LEAVES_OUT.has(s.code) && s.visits === r.main.visits
        ? 'no visits to leave out'
        : `${count(s.visits)} visits`;
  return [
    { ...r.main, title: 'Main result', note: `${count(r.main.visits)} visits` },
    ...r.sensitivity.map((s) => ({ ...s, note: `${s.code} · ${note(s)}` })),
  ];
}

/** "Every ratio is between 0.431 and 0.440", with what the intervals say about no difference. */
export function spread(
  rows: readonly { ratio: number; low: number | null; high: number | null }[],
): string {
  const ratios = rows.map((r) => r.ratio);
  const range = `Every ratio is between ${fixed(Math.min(...ratios))} and ${fixed(Math.max(...ratios))}`;
  const intervals = rows.filter((r) => r.low !== null && r.high !== null);
  const holding = intervals.filter((r) => r.low! <= 1 && r.high! >= 1).length;
  if (holding)
    return `${range}. ${holding} of ${intervals.length} intervals hold 1, which means no clear difference.`;
  if (intervals.every((r) => r.high! < 1)) return `${range}, and every interval is under 1.`;
  if (intervals.every((r) => r.low! > 1)) return `${range}, and every interval is over 1.`;
  return `${range}. Some intervals are under 1 and some are over 1.`;
}

const capital = (s: string): string => `${s[0].toUpperCase()}${s.slice(1)}`;

export function subgroups(r: Results): RatioRow[] {
  return r.subgroups.map((s) => ({
    ...s,
    title: capital(s.level),
    note: s.group,
  }));
}

export interface GridRow {
  site: string;
  cells: Results['cells'];
}

export function grid(r: Results): GridRow[] {
  const sites = [...new Set(r.cells.map((c) => c.site))].sort();
  return sites.map((site) => ({
    site,
    cells: r.cells.filter((c) => c.site === site).sort((a, b) => a.period - b.period),
  }));
}

/** How many TriageHub cells are faster than every paper cell of the same hospital. */
export function gridText(rows: readonly GridRow[]): string {
  const faster = rows.flatMap(({ cells }) => {
    const best = Math.min(...cells.filter((c) => c.mode === 'control').map((c) => c.medianMinutes));
    return cells.filter((c) => c.mode === 'triagehub').map((c) => c.medianMinutes < best);
  });
  const n = faster.filter(Boolean).length;
  return n === faster.length
    ? 'In every hospital, each TriageHub period is faster than each paper period.'
    : `${n} of ${faster.length} TriageHub periods are faster than every paper period of the same hospital.`;
}

/** "95.8%" over "5,494 of 5,735"; a count of 1 to 4 people stays hidden (ADR 0033). */
export const shareText = (s: EventShare): { main: string; detail: string } =>
  s.events === null
    ? { main: 'Under 5', detail: `of ${count(s.base)}` }
    : { main: `${s.percent!.toFixed(1)}%`, detail: `${count(s.events)} of ${count(s.base)}` };

export interface OutcomeRow {
  title: string;
  control: ReturnType<typeof shareText> | null;
  triagehub: ReturnType<typeof shareText> | null;
  /** False when words stand in the place of a difference. */
  measured: boolean;
  difference: string;
  detail: string;
}

export function outcomes(r: Results): OutcomeRow[] {
  return r.secondary.map((s) => {
    if (!s.control || !s.triagehub)
      return {
        title: s.title,
        control: null,
        triagehub: null,
        measured: false,
        difference: 'Not available',
        detail: s.notAvailable ?? '',
      };
    const shares = {
      title: s.title,
      control: shareText(s.control),
      triagehub: shareText(s.triagehub),
    };
    return typeof s.difference === 'number'
      ? {
          ...shares,
          measured: true,
          difference: `${signed(s.difference)} points`,
          detail: `${signed(s.low!)} to ${signed(s.high!)}`,
        }
      : {
          ...shares,
          measured: false,
          difference: 'Too few to compare',
          detail: s.allSuspectedDuplicates ? 'All may be second registrations' : '',
        };
  });
}

export function outcomesText(r: Results): string {
  const compared = r.secondary.filter((s) => typeof s.p === 'number');
  const clear = compared.filter((s) => s.p! < 0.05);
  if (!compared.length) return 'None of them could be compared.';
  return clear.length
    ? `A clear difference in: ${clear.map((s) => s.title.toLowerCase()).join(', ')}.`
    : `No clear difference in the ${compared.length} that could be compared.`;
}

/** The error of the main model on trials with a known answer, when it is more than chance (two standard errors). */
export function biasText({ fresh }: Method): string {
  if (Math.abs(fresh.bias) < 2 * fresh.biasError) return '';
  const percent = Math.abs(100 * (Math.exp(fresh.bias) - 1)).toFixed(1);
  return `On generated trials this puts the ratio of the main model about ${percent}% too ${fresh.bias < 0 ? 'low' : 'high'}. Check S1 is the safer reading.`;
}

/** What the intervals lose when a good or bad month carries over to the next one. */
export function carryText({ harder }: Method): string {
  const held = harder.filter((h) => h.carry > 0).map((h) => h.coverage.percent);
  return `When a good or bad month carries over to the next one, only ${Math.min(...held).toFixed(1)}% to ${Math.max(...held).toFixed(1)}% of the intervals hold the answer.`;
}

const ENDINGS: Readonly<Record<string, string>> = {
  absconded: 'Left without telling staff',
  admitted_icu: 'Admitted to ICU',
  admitted_ward: 'Admitted to a ward',
  died_in_ed: 'Died in the ED',
  discharged: 'Discharged',
  lama_dama: 'Left against medical advice',
  referred_higher_centre: 'Referred to a higher centre',
  sent_to_op_fast_track: 'Sent to the OP fast track',
};

export interface PeopleGroup {
  title: string;
  rows: { level: string; control: string; triagehub: string }[];
}

/** A hidden count can be more than 4: the next smallest is hidden with it, so it reads "hidden", never "under 5". */
export function people(r: Results): PeopleGroup[] {
  const shown = (n: number | null) => (n === null ? 'hidden' : count(n));
  const all = [
    ...r.characteristics,
    ...r.endings.map((e) => ({
      ...e,
      group: 'How the visit ended',
      level: ENDINGS[e.level] ?? e.level,
    })),
  ];
  return [...new Set(all.map((p) => p.group))].map((title) => ({
    title,
    rows: all
      .filter((p) => p.group === title)
      .map((p) => ({
        level: capital(p.level),
        control: shown(p.control),
        triagehub: shown(p.triagehub),
      })),
  }));
}

const TOTALS = new Set(['freeze', 'study', 'main']);
/** The steps of the flow table that take visits away. */
export const isLeftOut = (code: string): boolean => !TOTALS.has(code);
