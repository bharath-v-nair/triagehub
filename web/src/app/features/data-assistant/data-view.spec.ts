import type { Schemas } from '../../core/api/api';
import { cellText, columnTitle, numericColumns, reportRows, resultNotes } from './data-view';

type Run = Schemas['DataRun'];
type Week = Schemas['PilotWeekReport'];

const run: Run = {
  outcome: 'ran',
  columns: ['zone', 'patients'],
  rows: [
    ['red', 41],
    ['yellow', 90],
  ],
  ordered: true,
  more: false,
  hiddenCells: 0,
  hiddenRows: 0,
  message: null,
};

const week: Week = {
  fromWeek: 12,
  toWeek: 12,
  arrivals: 2843,
  coverage: 0.912,
  nightCoverage: 0.8049,
  completeness: 0.94,
  medianTriageMinutes: 8.5,
  duplicateShare: 0.021,
  rangeWarnings: 14,
  outages: 1,
};

describe('a query result in words', () => {
  it('says nothing extra when every group is shown in order', () =>
    expect(resultNotes(run)).toEqual([]));

  it('says which groups and counts are hidden, and why', () => {
    expect(resultNotes({ ...run, hiddenRows: 1 })).toEqual([
      '1 group is left out: it has fewer than 5 patients.',
    ]);
    expect(resultNotes({ ...run, hiddenRows: 3, hiddenCells: 2 })).toEqual([
      '3 groups are left out: each has fewer than 5 patients.',
      '“<5” stands for a count from 1 to 4. The exact number is hidden.',
    ]);
  });

  it('says when there were more rows, and when the order means nothing', () => {
    expect(resultNotes({ ...run, more: true, ordered: false })).toEqual([
      'The query found more than 200 rows. The rest are not here.',
      'Rows have no fixed order.',
    ]);
  });

  it('does not doubt the order of one complete row', () =>
    expect(resultNotes({ ...run, rows: [['red', 41]], ordered: false })).toEqual([]));

  it('writes an empty value in words, unlike a hidden count, and a yes/no as a word, and keeps numbers as sent', () => {
    expect([null, true, false, 2026, 0, '<5'].map(cellText)).toEqual([
      'No value',
      'Yes',
      'No',
      '2026',
      '0',
      '<5',
    ]);
  });

  it('aligns a column as numbers only when every value is a number, a hidden count or empty', () => {
    expect(
      numericColumns({
        ...run,
        columns: ['zone', 'patients', 'late', 'nothing', 'mixed'],
        rows: [
          ['red', 41, '<5', null, 1],
          ['green', 50, null, null, 'x'],
        ],
      }),
    ).toEqual([false, true, true, false, false]);
  });

  it('reads a column name as words', () => expect(columnTitle('pilot_week')).toBe('pilot week'));
});

describe('the weekly report in words', () => {
  const values = (w: Week) => Object.fromEntries(reportRows(w).map((r) => [r.label, r.value]));

  it('names what each figure is a share of, and shows the median in minutes', () => {
    expect(values(week)).toEqual({
      Arrivals: '2,843',
      'Triaged in the app, live shifts': '91.2%',
      'Triaged in the app, live nights': '80.5%',
      'All 5 vitals, of triaged patients': '94%',
      'Median time to triage': '8.5 min',
      'Duplicates per 100 app triages': '2.1',
      'Out-of-range vitals corrected': '14',
      'Wi-Fi or power outages': '1',
    });
  });

  it('a paper week never reads as a week without errors: the app figures say the app was not in use', () => {
    const paper = values({
      ...week,
      coverage: null,
      nightCoverage: null,
      duplicateShare: null,
      rangeWarnings: 0,
    });
    expect(Object.values(paper).filter((v) => v === 'App not in use')).toHaveLength(4);
    expect(paper['Out-of-range vitals corrected']).toBe('App not in use');
    expect(paper['All 5 vitals, of triaged patients']).toBe('94%');
  });

  it('says why a figure is missing: no live night yet, 1 to 4 warnings hidden, or nothing measured', () => {
    const early = values({ ...week, nightCoverage: null, rangeWarnings: null, completeness: null });
    expect(early['Triaged in the app, live shifts']).toBe('91.2%');
    expect(early['Triaged in the app, live nights']).toBe('App not in use');
    expect(early['Out-of-range vitals corrected']).toBe('Fewer than 5');
    expect(early['All 5 vitals, of triaged patients']).toBe('No data');
  });
});
