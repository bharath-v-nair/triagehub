import type { Schemas } from '../../core/api/api';

export type PublicFigures = Schemas['PublicFigures'];

const day = (iso: string, year = false) =>
  new Date(`${iso}T00:00:00Z`)
    .toLocaleDateString('en-GB', {
      day: 'numeric',
      month: 'short',
      ...(year ? { year: 'numeric' } : {}),
      timeZone: 'UTC',
    })
    .replace('Sept', 'Sep');

/** "7 Dec": the Monday under a bar. */
export const monday = (startsOn: string): string => day(startsOn);

const plus6 = (iso: string) =>
  new Date(Date.parse(`${iso}T00:00:00Z`) + 6 * 86_400_000).toISOString().slice(0, 10);

export const sundayOf = (startsOn: string): string => day(plus6(startsOn));

/** "7 to 13 Dec", "30 Nov to 6 Dec": all days of a week. */
export const weekName = (startsOn: string): string =>
  startsOn.slice(0, 7) === plus6(startsOn).slice(0, 7)
    ? `${Number(startsOn.slice(8))} to ${sundayOf(startsOn)}`
    : `${day(startsOn)} to ${sundayOf(startsOn)}`;

/** How many hospitals have a figure at all, and whether that number changes from week to week. */
export function coverage(f: PublicFigures): { hospitals: number; varies: boolean } {
  return {
    hospitals: f.sites.filter((s) => s.arrivals !== null).length,
    varies: new Set(f.weeks.map((w) => w.hospitals)).size > 1,
  };
}

/** "30 Nov to 13 Dec 2026"; both years when they differ. */
export const span = (from: string, to: string): string =>
  `${day(from, from.slice(0, 4) !== to.slice(0, 4))} to ${day(to, true)}`;

/** A figure that is not shown is a dash: 0 would say that nobody came. */
export const count = (n: number | null): string => (n === null ? '–' : n.toLocaleString('en-IN'));

export function headline(f: PublicFigures): string {
  return f.arrivals === null
    ? 'No figures to show yet'
    : `About ${count(f.arrivals)} emergency visits in ${f.weeks.length} weeks`;
}

/** Heights in percent of the scale's top; null where there is no figure. */
export const bars = (values: readonly (number | null)[], top: number): (number | null)[] =>
  values.map((v) => (v === null || top <= 0 ? null : (v / top) * 100));

export function latestWithFigure(f: PublicFigures): number {
  return Math.max(0, f.weeks.map((w) => w.arrivals !== null).lastIndexOf(true));
}
