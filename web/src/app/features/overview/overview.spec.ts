import {
  cell,
  formatMinutes,
  formatPercent,
  headline,
  modeLine,
  shortDate,
  siteSubtitle,
  type Overview,
  type SiteOverview,
} from './overview';

const site = (
  code: string,
  mode: SiteOverview['mode'],
  switchesOn: string | null,
): SiteOverview => ({
  siteId: code,
  code,
  name: `Trial site ${code}`,
  district: null,
  mode,
  switchesOn,
  today: {
    arrivals: 0,
    triaged: 0,
    doorToTriageMinutes: null,
    seenByDoctor: 0,
    doorToDoctorMinutes: null,
  },
  last7Days: { days: 7, arrivals: 0, complete: 0, retriageDue: 0, retriageOnTime: 0 },
  periods: [],
});

describe('S8 overview view model', () => {
  it('never shows a missing wait or an empty percentage as zero', () => {
    expect(formatMinutes(null)).toBe('—');
    expect(formatMinutes(0)).toBe('0 min');
    expect(formatMinutes(11)).toBe('11 min');
    expect(formatPercent(0, 0)).toBe('—');
    expect(formatPercent(87, 100)).toBe('87%');
    expect(formatPercent(2, 3)).toBe('67%');
  });

  it('writes dates the Indian way without shifting the day', () => {
    expect(shortDate('2026-10-29')).toBe('29 Oct');
    expect(shortDate('2027-01-01')).toBe('1 Jan');
    expect(shortDate(null)).toBe('');
  });

  it('says when a site switched or will switch, and "not scheduled" rather than guessing', () => {
    expect(modeLine({ mode: 'triagehub', switchesOn: '2026-07-31' }, '2026-11-10')).toBe(
      'Since 31 Jul',
    );
    expect(modeLine({ mode: 'control', switchesOn: '2026-11-28' }, '2026-11-10')).toBe(
      'Switches 28 Nov',
    );
    expect(modeLine({ mode: null, switchesOn: null }, '2026-11-10')).toBe('Not scheduled today');
  });

  it('does not repeat the code under a pseudonymised site name, but keeps the lead site', () => {
    expect(siteSubtitle({ code: 'S01', name: 'Trial site S01 (lead)' })).toBe('Lead site');
    expect(siteSubtitle({ code: 'S02', name: 'Trial site S02' })).toBe('');
    expect(siteSubtitle({ code: 'S03', name: 'GMC Kollam' })).toBe('GMC Kollam');
  });

  it('heads the page with the period, sites on TriageHub and the next switch', () => {
    const o: Overview = {
      asOf: '2026-11-10T08:30:00Z',
      today: '2026-11-10',
      currentPeriod: 4,
      periods: Array.from({ length: 8 }, (_, i) => ({
        index: i,
        startsOn: i === 4 ? '2026-10-29' : '2026-07-01',
        endsOn: i === 4 ? '2026-11-27' : '2026-07-30',
      })),
      sites: [
        site('S04', 'triagehub', '2026-10-29'),
        site('S06', 'control', '2026-12-28'),
        site('S05', 'control', '2026-11-28'),
      ],
    };

    expect(headline(o)).toEqual({
      period: 'Period 5 of 8',
      range: '29 Oct – 27 Nov',
      onTriageHub: 1,
      sites: 3,
      next: { code: 'S05', on: '28 Nov' },
    });
    expect(headline({ ...o, currentPeriod: null }).period).toBe('Outside the schedule');
  });

  it('labels each wedge cell in words, and a planned period has no numbers', () => {
    const done = cell(
      { code: 'S01' },
      { index: 0, mode: 'control', state: 'past', arrivals: 7812, doorToTriageMinutes: 24 },
    );
    expect(done).toMatchObject({ median: '24 min', minutes: '24', count: '7,812' });
    expect(done.label).toBe(
      'S01, period 1: Control, done, median door to triage 24 min, 7,812 arrivals',
    );

    const planned = cell(
      { code: 'S07' },
      { index: 7, mode: 'triagehub', state: 'planned', arrivals: null, doorToTriageMinutes: null },
    );
    expect(planned).toMatchObject({ median: '', count: '' });
    expect(planned.label).toBe('S07, period 8: TriageHub, planned');
  });

  it('uses Indian digit grouping for large counts', () => {
    expect(
      cell(
        { code: 'S01' },
        { index: 1, mode: 'triagehub', state: 'past', arrivals: 123456, doorToTriageMinutes: 11 },
      ).count,
    ).toBe('1,23,456');
  });
});
