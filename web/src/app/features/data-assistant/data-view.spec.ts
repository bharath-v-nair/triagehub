import type { Schemas } from '../../core/api/api';
import { cellText, columnTitle, numericColumns, resultNotes } from './data-view';

type Run = Schemas['DataRun'];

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
