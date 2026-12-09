import type { Schemas } from '../../core/api/api';
import { LOWERING_REASONS } from '../triage/triage-command';

export type Overview = Schemas['Overview'];
export type SiteOverview = Schemas['SiteOverview'];
type Period = SiteOverview['periods'][number];

const MODE: Record<string, string> = {
  control: 'Control',
  triagehub: 'TriageHub',
  transition: 'Switching',
  training: 'Training',
};

export const modeLabel = (mode: string | null | undefined): string =>
  mode ? (MODE[mode] ?? mode) : 'Not scheduled';

const count = new Intl.NumberFormat('en-IN');
export const formatCount = (n: number): string => count.format(n);

/** "11 min"; a dash when nobody has been triaged or seen yet (never 0, which would read as "no wait"). */
export const formatMinutes = (m: number | null | undefined): string =>
  m == null ? '—' : `${m} min`;

/** Whole percent of part in whole; a dash when there is nothing to count. */
export function formatPercent(part: number, whole: number): string {
  return whole > 0 ? `${Math.round((part / whole) * 100)}%` : '—';
}

const MONTHS = ['Jan', 'Feb', 'Mar', 'Apr', 'May', 'Jun', 'Jul', 'Aug', 'Sep', 'Oct', 'Nov', 'Dec'];
/** "2026-10-29" → "29 Oct" (a calendar date, no time zone involved). */
export function shortDate(iso: string | null | undefined): string {
  if (!iso) return '';
  const [, m, d] = iso.split('-').map(Number);
  return `${d} ${MONTHS[m - 1]}`;
}

/**
 * The line under a site's code: its name when the name says more than the code. The pseudonymised names ("Trial site
 * S01 (lead)") repeat the code, so only what is left ("Lead site") is shown.
 */
export function siteSubtitle(site: Pick<SiteOverview, 'code' | 'name'>): string {
  const placeholder = `Trial site ${site.code}`;
  if (!site.name.startsWith(placeholder)) return site.name;
  return /\(lead\)/i.test(site.name.slice(placeholder.length)) ? 'Lead site' : '';
}

/** The site's mode in words, with the date that matters: when it switched, or when it will. */
export function modeLine(site: Pick<SiteOverview, 'mode' | 'switchesOn'>, today: string): string {
  if (!site.mode) return 'Not scheduled today';
  if (site.mode === 'triagehub')
    return site.switchesOn ? `Since ${shortDate(site.switchesOn)}` : 'On TriageHub';
  if (site.mode === 'control' && site.switchesOn && site.switchesOn > today)
    return `Switches ${shortDate(site.switchesOn)}`;
  return modeLabel(site.mode);
}

export interface Headline {
  period: string;
  range: string;
  onTriageHub: number;
  sites: number;
  next: { code: string; on: string } | null;
}

/** "Period 5 of 8 · 29 Oct – 27 Nov · 4 of 7 sites on TriageHub · next switch S05 on 28 Nov". */
export function headline(o: Overview): Headline {
  const current = o.periods.find((p) => p.index === o.currentPeriod);
  const upcoming = o.sites
    .filter((s) => s.mode !== 'triagehub' && s.switchesOn && s.switchesOn > o.today)
    .sort((a, b) => (a.switchesOn! < b.switchesOn! ? -1 : 1))[0];
  return {
    period: current ? `Period ${current.index + 1} of ${o.periods.length}` : 'Outside the schedule',
    range: current ? `${shortDate(current.startsOn)} – ${shortDate(current.endsOn)}` : '',
    onTriageHub: o.sites.filter((s) => s.mode === 'triagehub').length,
    sites: o.sites.length,
    next: upcoming ? { code: upcoming.code, on: shortDate(upcoming.switchesOn) } : null,
  };
}

export interface Cell {
  index: number;
  mode: string;
  state: Period['state'];
  median: string;
  /** The median's number alone ("24", or "—"), for narrow screens. */
  minutes: string;
  count: string;
  label: string;
}

/** One wedge cell: the median door-to-triage and the arrivals; a planned period shows its mode only. */
export function cell(site: Pick<SiteOverview, 'code'>, p: Period): Cell {
  const mode = modeLabel(p.mode);
  const planned = p.state === 'planned';
  const median = planned ? '' : formatMinutes(p.doorToTriageMinutes);
  const count = planned || p.arrivals == null ? '' : formatCount(p.arrivals);
  const when = planned ? 'planned' : p.state === 'current' ? 'this period so far' : 'done';
  const label = planned
    ? `${site.code}, period ${p.index + 1}: ${mode}, planned`
    : `${site.code}, period ${p.index + 1}: ${mode}, ${when}, median door to triage ${median}, ${count} arrivals`;
  const minutes = planned
    ? ''
    : p.doorToTriageMinutes == null
      ? '—'
      : String(p.doorToTriageMinutes);
  return { index: p.index, mode: p.mode, state: p.state, median, minutes, count, label };
}

export interface ModeFigure {
  /** Median of the site-period medians, whole minutes; null when no period has a figure yet. */
  minutes: number | null;
  /** How many site-periods it is taken over. */
  periods: number;
}

function median(values: number[]): number | null {
  if (!values.length) return null;
  const v = [...values].sort((a, b) => a - b);
  const mid = v.length >> 1;
  return Math.round(v.length % 2 ? v[mid] : (v[mid - 1] + v[mid]) / 2);
}

/**
 * A crude look at the trial's question for the wedge card: door to triage under control and under TriageHub, as the
 * median of the site-period medians over periods that have a figure (done or so far). Not adjusted for calendar time
 * or site, as the trial's analysis will be, so the screen calls it crude. Planned periods, training and switching
 * periods, and periods with no figure are left out.
 */
export function crudeComparison(sites: Pick<SiteOverview, 'periods'>[]): {
  control: ModeFigure;
  triagehub: ModeFigure;
} {
  const byMode = (mode: Period['mode']): ModeFigure => {
    const values = sites.flatMap((s) =>
      s.periods
        .filter((p) => p.mode === mode && p.state !== 'planned' && p.doorToTriageMinutes != null)
        .map((p) => p.doorToTriageMinutes as number),
    );
    return { minutes: median(values), periods: values.length };
  };
  return { control: byMode('control'), triagehub: byMode('triagehub') };
}

type Lowering = NonNullable<Period['lowering']>;

export interface LoweringFigure {
  /** "8%", or a dash when there is no triage to count. */
  rate: string;
  detail: string;
}

export interface LoweringRow {
  /** False until the site has a past or current TriageHub period: no figure to show. */
  onTriageHub: boolean;
  /** The current period, when the site is on TriageHub in it. */
  thisPeriod: LoweringFigure | null;
  /** Every past and current TriageHub period together. */
  sinceSwitch: LoweringFigure | null;
  /** The reasons used since the switch, most used first; none when nothing was lowered. */
  reasons: { code: string; label: string; count: number }[];
}

/** Whole percent, but "<1%" when some were lowered: 1 in 300 is a signal (hazard H16), not "0%". */
function loweringPercent(lowered: number, triages: number): string {
  return lowered > 0 && lowered / triages < 0.005 ? '<1%' : formatPercent(lowered, triages);
}

function loweringFigure(l: Pick<Lowering, 'triages' | 'lowered'>): LoweringFigure {
  return l.triages > 0
    ? {
        rate: loweringPercent(l.lowered, l.triages),
        detail: `${formatCount(l.lowered)} of ${formatCount(l.triages)}`,
      }
    : { rate: '—', detail: 'no triages yet' };
}

/**
 * A site's lowering rate (ADR 0023 §6): lowered triages ÷ all triages, in TriageHub periods only (a control period's
 * triages were not made in TriageHub), for the current period and since the switch, with the reasons most used first.
 */
export function loweringRow(
  site: Pick<SiteOverview, 'periods'>,
  currentPeriod: number | null,
): LoweringRow {
  const used = site.periods.filter(
    (p): p is Period & { lowering: Lowering } =>
      p.mode === 'triagehub' && p.state !== 'planned' && !!p.lowering,
  );
  if (!used.length) return { onTriageHub: false, thisPeriod: null, sinceSwitch: null, reasons: [] };
  const current = used.find((p) => p.index === currentPeriod);
  const total = {
    triages: used.reduce((n, p) => n + p.lowering.triages, 0),
    lowered: used.reduce((n, p) => n + p.lowering.lowered, 0),
  };
  const reasons = LOWERING_REASONS.map((r) => ({
    code: r.code,
    label: r.label,
    count: used.reduce((n, p) => n + (p.lowering.reasons[r.code] ?? 0), 0),
  }))
    .filter((r) => r.count > 0)
    .sort((a, b) => b.count - a.count);
  return {
    onTriageHub: true,
    thisPeriod: current ? loweringFigure(current.lowering) : null,
    sinceSwitch: loweringFigure(total),
    reasons,
  };
}
