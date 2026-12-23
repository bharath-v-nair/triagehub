import { formatNumber } from '@angular/common';
import type { Schemas } from '../../core/api/api';

type Run = Schemas['DataRun'];
type Week = Schemas['PilotWeekReport'];
export type Cell = Run['rows'][number][number];

/** What the server writes in place of a count from 1 to 4 (ADR 0032, small-number suppression). */
const HIDDEN = '<5';

/** What the table does not show, in plain words: hidden groups and counts, rows over the limit, and a meaningless order. */
export function resultNotes(run: Run): string[] {
  const notes: string[] = [];
  if (run.more) notes.push('The query found more than 200 rows. The rest are not here.');
  if (run.hiddenRows === 1) notes.push('1 group is left out: it has fewer than 5 patients.');
  else if (run.hiddenRows > 1)
    notes.push(`${run.hiddenRows} groups are left out: each has fewer than 5 patients.`);
  if (run.hiddenCells > 0)
    notes.push('“<5” stands for a count from 1 to 4. The exact number is hidden.');
  // One row has no order to doubt.
  if (!run.ordered && (run.rows.length > 1 || run.more)) notes.push('Rows have no fixed order.');
  return notes;
}

/** Numbers stay as sent (no thousands comma): a column may hold a week or a year. */
export function cellText(value: Cell): string {
  if (value === null) return 'No value';
  if (typeof value === 'boolean') return value ? 'Yes' : 'No';
  return String(value);
}

export function numericColumns(run: Run): boolean[] {
  return run.columns.map((_, c) => {
    const values = run.rows.map((r) => r[c]).filter((v) => v !== null);
    return values.length > 0 && values.every((v) => typeof v === 'number' || v === HIDDEN);
  });
}

export function columnTitle(name: string): string {
  return name.replaceAll('_', ' ');
}

const number = (n: number) => formatNumber(n, 'en-US', '1.0-1');
const share = (n: number) => `${number(n * 100)}%`;

/**
 * The ADR 0030 measures of one week. Each label names what the figure is a share of, because none of them is a share of
 * all arrivals. In a week with no app shift the app's figures say so: a 0 there would read as "no errors on paper".
 */
export function reportRows(w: Week): { label: string; value: string }[] {
  const show = (n: number | null, format: (n: number) => string, missing = 'No data') =>
    n === null ? missing : format(n);
  const inApp = (n: number | null, format: (n: number) => string, missing?: string) =>
    w.coverage === null ? 'App not in use' : show(n, format, missing);
  return [
    { label: 'Arrivals', value: show(w.arrivals, number) },
    { label: 'Triaged in the app, live shifts', value: inApp(w.coverage, share) },
    {
      label: 'Triaged in the app, live nights',
      value: inApp(w.nightCoverage, share, 'App not in use'),
    },
    { label: 'All 5 vitals, of triaged patients', value: show(w.completeness, share) },
    {
      label: 'Median time to triage',
      value: show(w.medianTriageMinutes, (n) => `${number(n)} min`),
    },
    {
      label: 'Duplicates per 100 app triages',
      value: inApp(w.duplicateShare, (n) => number(n * 100)),
    },
    {
      label: 'Out-of-range vitals corrected',
      value: inApp(w.rangeWarnings, number, 'Fewer than 5'),
    },
    { label: 'Wi-Fi or power outages', value: number(w.outages) },
  ];
}
