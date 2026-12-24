import type { Schemas } from '../../core/api/api';

export type ReportRow = Schemas['ReportList']['reports'][number];
export type Report = Schemas['Report'];
export type SiteReport = Schemas['SiteReport'];
export type FunderReport = Schemas['FunderReport'];
export type Kind = Schemas['ReportKind'];
export type Recipient = Schemas['ReportRecipient'];
type SiteProgress = FunderReport['sites'][number];

export const KINDS: Readonly<Record<Kind, string>> = {
  daily: 'Daily',
  weekly: 'Weekly',
  monthly: 'Monthly',
  funder: 'Progress for the funder',
};

export const TITLES: Readonly<Record<Kind, string>> = {
  daily: 'Daily triage report',
  weekly: 'Weekly triage report',
  monthly: 'Monthly consolidated triage report',
  funder: 'Study progress report',
};

export const RECIPIENTS: Readonly<Record<Recipient, string>> = {
  dhs: 'Director of Health Services',
  dme: 'Director of Medical Education',
  institution: 'Head of the hospital',
  funder: 'Study funder',
};

/** A report goes to who asked for it: hospital figures never have the funder as a choice. */
export const recipientsOf = (kind: Kind): Recipient[] =>
  kind === 'funder' ? ['funder'] : ['dhs', 'dme', 'institution'];

export const STATUS: Readonly<Record<ReportRow['status'], string>> = {
  new: 'New',
  opened: 'Opened',
  forwarded: 'Sent',
};

const format = (options: Intl.DateTimeFormatOptions) =>
  new Intl.DateTimeFormat('en-GB', { ...options, timeZone: 'UTC' });
const DAY = format({ weekday: 'short', day: 'numeric', month: 'short', year: 'numeric' });
const SHORT = format({ day: 'numeric', month: 'short' });
const DATE = format({ day: 'numeric', month: 'short', year: 'numeric' });
const MONTH = format({ month: 'long', year: 'numeric' });
const utc = (day: string) => new Date(`${day}T00:00:00Z`);

export const date = (day: string | null): string => (day ? DATE.format(utc(day)) : '–');

/** "Mon, 9 Nov 2026", "2 Nov to 8 Nov 2026", "October 2026". */
export function periodText(r: { kind: Kind; from: string; to: string }): string {
  if (r.kind === 'daily') return DAY.format(utc(r.from));
  if (r.kind === 'weekly')
    return `${r.from.slice(0, 4) === r.to.slice(0, 4) ? SHORT.format(utc(r.from)) : date(r.from)} to ${date(r.to)}`;
  return MONTH.format(utc(r.from));
}

export const count = (n: number): string => n.toLocaleString('en-IN');

/** Rounded down, so 100% means all; a dash when there is nothing to divide by or the part is not known. */
export function share(part: number | null, whole: number): string {
  return part === null || whole <= 0 ? '–' : `${Math.floor((part / whole) * 100)}%`;
}

/** Said when all but the arrivals and the re-triage comes from fewer records than there were arrivals. */
export function detailNote(r: SiteReport): string | null {
  return r.figures.arrivals < r.arrivals
    ? `Only ${count(r.figures.arrivals)} of ${count(r.arrivals)} arrivals have a full record here. All other counts and waits come from those ${count(r.figures.arrivals)}; re-triage covers all.`
    : null;
}

/** One site's switch against the plan at the end of the period; a planned day that passed is never shown as switched. */
export function switchText(s: SiteProgress, periodEnd: string): string {
  if (s.switched) {
    const days = s.plannedSwitch ? dayGap(s.plannedSwitch, s.switched) : 0;
    const against =
      days === 0 ? 'as planned' : `${Math.abs(days)} d ${days > 0 ? 'late' : 'early'}`;
    return s.plannedSwitch ? `Switched, ${against}` : 'Switched';
  }
  if (!s.planNow) return 'No date planned';
  return s.planNow <= periodEnd ? 'Planned day passed, no switch recorded' : 'Not yet';
}

const dayGap = (from: string, to: string) =>
  Math.round((utc(to).getTime() - utc(from).getTime()) / 86_400_000);

/** Bars of the arrivals per day, highest day 100%. The first highest and the first lowest day carry their number. */
export function dayBars(days: SiteReport['days']) {
  const all = days.map((d) => d.arrivals);
  const max = Math.max(1, ...all);
  const marked = [all.indexOf(Math.max(...all)), all.indexOf(Math.min(...all))];
  return days.map((d, i) => ({
    ...d,
    label: SHORT.format(utc(d.day)),
    pct: Math.round((d.arrivals / max) * 100),
    mark: marked.includes(i),
  }));
}
