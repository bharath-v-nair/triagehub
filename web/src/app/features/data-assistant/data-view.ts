import type { Schemas } from '../../core/api/api';

type Run = Schemas['DataRun'];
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
