import {
  type Results,
  checks,
  gridText,
  grid,
  headline,
  outcomes,
  outcomesText,
  pText,
  people,
  position,
  spread,
} from './results-view';

const main = { ratio: 0.435, low: 0.405, high: 0.468, p: 0, visits: 13658 } as Results['main'];
const share = (events: number | null, base: number, percent: number | null) => ({
  events,
  base,
  percent,
});

describe('study results in words', () => {
  it('says how much sooner, with the interval the right way round', () =>
    expect(headline(main)).toBe(
      'Triage came 56.5% sooner with TriageHub (95% interval 53.2% to 59.5%).',
    ));
  it('claims nothing when the interval holds 1, and says it when triage came later', () => {
    expect(headline({ ...main, ratio: 0.95, low: 0.88, high: 1.02 })).toMatch(/does not show/);
    expect(headline({ ...main, ratio: 1.2, low: 1.1, high: 1.3 })).toMatch(/later/);
  });
  it.each([
    [0, '<0.0001'],
    [0.0002, '0.0002'],
    [0.5393, '0.5393'],
  ])('p %s reads %s', (p, text) => expect(pText(p)).toBe(text));

  it('puts half and double the time equally far from no difference', () => {
    expect(position(1) - position(0.5)).toBeCloseTo(position(0.8) - position(0.4), 6);
    expect(position(0.01)).toBe(0);
    expect(position(9)).toBe(100);
  });

  it('puts the main result first, and a check without an interval says why', () => {
    const rows = checks({
      main,
      sensitivity: [
        {
          code: 'S2',
          title: 'Permutation test',
          visits: 9,
          ratio: 0.44,
          low: null,
          high: null,
          p: 0.0002,
          orders: 5040,
        },
      ],
    } as unknown as Results);
    expect(rows.map((r) => r.title)).toEqual(['Main result', 'Permutation test']);
    expect(rows[1].note).toBe('S2 · 5,040 orders of the hospitals, no interval');
    expect(spread(rows)).toBe('Every ratio is between 0.435 and 0.440, and no interval reaches 1.');
    expect(spread([...rows, { ratio: 0.9, high: 1.05 }])).toMatch(
      /At least one interval reaches 1/,
    );
  });

  it('claims that every period is faster only when it is', () => {
    const cells = (last: number) =>
      [
        ['S01', 'control', 24],
        ['S01', 'triagehub', 9],
        ['S01', 'triagehub', last],
      ].map(([site, mode, medianMinutes], period) => ({
        site,
        mode,
        medianMinutes,
        period,
        visits: 1,
      }));
    const say = (last: number) => gridText(grid({ cells: cells(last) } as unknown as Results));
    expect(say(10)).toMatch(/^In every hospital/);
    expect(say(30)).toMatch(/^1 of 2/);
  });

  it('shows a hidden count, a missing outcome and a difference each in its own words', () => {
    const r = {
      secondary: [
        {
          code: 'a',
          title: 'Complete',
          control: share(5494, 5735, 95.8),
          triagehub: share(7605, 7923, 96),
          difference: 0.4,
          low: -0.9,
          high: 1.7,
          p: 0.5393,
        },
        {
          code: 'b',
          title: 'Left',
          control: share(0, 5735, 0),
          triagehub: share(null, 7925, null),
          difference: null,
          low: null,
          high: null,
          p: null,
          allSuspectedDuplicates: true,
        },
        { code: 'c', title: 'Re-triage', notAvailable: 'Not in the freeze.' },
      ],
    } as unknown as Results;
    const [complete, left, retriage] = outcomes(r);
    expect(complete).toMatchObject({ difference: '+0.4 points', detail: '−0.9 to +1.7' });
    expect(left.triagehub).toEqual({ main: 'Under 5', detail: 'of 7,925' });
    expect(left.difference).toBe('Too few to compare');
    expect(retriage).toMatchObject({
      control: null,
      difference: 'Not available',
      detail: 'Not in the freeze.',
    });
    expect(outcomesText(r)).toMatch(/^No clear difference/);
  });

  it('never calls a hidden patient count "under 5", because it can be more', () => {
    const [row] = people({
      characteristics: [{ group: 'Sex', level: 'other', control: null, triagehub: 12 }],
      endings: [],
    } as unknown as Results);
    expect(row).toMatchObject({ level: 'Other', control: 'hidden', triagehub: '12' });
  });
});
