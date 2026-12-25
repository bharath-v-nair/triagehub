import {
  type PublicFigures,
  bars,
  count,
  coverage,
  headline,
  latestWithFigure,
  span,
  weekName,
} from './public-figures';

const FIGURES: PublicFigures = {
  isDemo: true,
  computedAt: '2026-12-21T03:30:00Z',
  from: '2026-11-30',
  to: '2026-12-13',
  hiddenBelow: 10,
  roundedTo: 10,
  arrivals: 1240,
  weeks: [
    { startsOn: '2026-11-30', arrivals: 300, hospitals: 6 },
    { startsOn: '2026-12-07', arrivals: null, hospitals: 0 },
  ],
  sites: [
    { code: 'S01', name: 'Site 1', arrivals: 300, weeks: [300, null] },
    { code: 'S02', name: 'Site 2', arrivals: null, weeks: [null, null] },
  ],
};

describe('public figures', () => {
  it('says the main figure in words, rounded', () => {
    expect(headline(FIGURES)).toBe('About 1,240 emergency visits in 2 weeks');
    expect(headline({ ...FIGURES, arrivals: null })).toBe('No figures to show yet');
  });

  it('writes the days it covers', () => {
    expect(span('2026-11-30', '2026-12-13')).toBe('30 Nov to 13 Dec 2026');
    expect(span('2026-12-07', '2027-01-03')).toBe('7 Dec 2026 to 3 Jan 2027');
  });

  it('names a week by its days', () => {
    expect(weekName('2026-12-07')).toBe('7 to 13 Dec');
    expect(weekName('2026-11-30')).toBe('30 Nov to 6 Dec');
  });

  it('says how many hospitals the figures come from, and that this changes', () => {
    expect(coverage(FIGURES)).toEqual({ hospitals: 1, varies: true });
  });

  it('draws bars on one scale and nothing where there is no figure', () => {
    expect(bars([50, null, 100], 200)).toEqual([25, null, 50]);
    expect(bars([null], 0)).toEqual([null]);
  });

  it('a week without a figure reads as a dash, never as 0', () => {
    expect(count(null)).toBe('–');
    expect(count(12340)).toBe('12,340');
  });

  it('starts at the newest week that has a figure', () => {
    expect(latestWithFigure(FIGURES)).toBe(0);
    expect(latestWithFigure({ ...FIGURES, weeks: [] })).toBe(0);
  });
});
