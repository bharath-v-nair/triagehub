import {
  cell,
  crudeComparison,
  formatMinutes,
  formatPercent,
  headline,
  loweringRow,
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
      {
        index: 0,
        mode: 'control',
        state: 'past',
        arrivals: 7812,
        doorToTriageMinutes: 24,
        lowering: null,
      },
    );
    expect(done).toMatchObject({ median: '24 min', minutes: '24', count: '7,812' });
    expect(done.label).toBe(
      'S01, period 1: Control, done, median door to triage 24 min, 7,812 arrivals',
    );

    const planned = cell(
      { code: 'S07' },
      {
        index: 7,
        mode: 'triagehub',
        state: 'planned',
        arrivals: null,
        doorToTriageMinutes: null,
        lowering: null,
      },
    );
    expect(planned).toMatchObject({ median: '', count: '' });
    expect(planned.label).toBe('S07, period 8: TriageHub, planned');
  });

  it('uses Indian digit grouping for large counts', () => {
    expect(
      cell(
        { code: 'S01' },
        {
          index: 1,
          mode: 'triagehub',
          state: 'past',
          arrivals: 123456,
          doorToTriageMinutes: 11,
          lowering: null,
        },
      ).count,
    ).toBe('1,23,456');
  });

  it('compares door to triage by mode over periods with data only, and says nothing from no data', () => {
    const p = (
      index: number,
      mode: SiteOverview['periods'][number]['mode'],
      state: 'past' | 'current' | 'planned',
      doorToTriageMinutes: number | null,
    ) => ({ index, mode, state, arrivals: 100, doorToTriageMinutes, lowering: null });
    const a = {
      ...site('S01', 'triagehub', null),
      periods: [
        p(0, 'control', 'past', 20),
        p(1, 'triagehub', 'past', 9),
        p(2, 'triagehub', 'current', 11),
      ],
    };
    const b = {
      ...site('S02', 'control', null),
      periods: [
        p(0, 'control', 'past', 24),
        p(1, 'control', 'past', null),
        p(2, 'control', 'current', 22),
        // Planned periods have no figures yet, and a training period is neither arm.
        p(3, 'triagehub', 'planned', 5),
        p(4, 'training', 'past', 1),
      ],
    };
    expect(crudeComparison([a, b])).toEqual({
      control: { minutes: 22, periods: 3 },
      triagehub: { minutes: 10, periods: 2 },
    });
    // An even count with a half-minute middle rounds up: 9 and 12 → 11.
    expect(
      crudeComparison([
        {
          ...site('S04', 'triagehub', null),
          periods: [p(1, 'triagehub', 'past', 9), p(2, 'triagehub', 'past', 12)],
        },
      ]).triagehub,
    ).toEqual({ minutes: 11, periods: 2 });
    expect(crudeComparison([site('S03', 'control', null)])).toEqual({
      control: { minutes: null, periods: 0 },
      triagehub: { minutes: null, periods: 0 },
    });
  });

  describe('lowering a zone (ADR 0023 §6)', () => {
    const none = {
      remeasured_normal: 0,
      normal_for_patient: 0,
      wrong_reading: 0,
      doctor_advised: 0,
      clinical_judgement: 0,
      other: 0,
    };
    type P = SiteOverview['periods'][number];
    const period = (
      index: number,
      mode: P['mode'],
      state: P['state'],
      triages: number,
      reasons: Partial<typeof none> = {},
    ): P => {
      const r = { ...none, ...reasons };
      const lowered = Object.values(r).reduce((a, b) => a + b, 0);
      return {
        index,
        mode,
        state,
        arrivals: state === 'planned' ? null : triages,
        doorToTriageMinutes: null,
        lowering: state === 'planned' ? null : { triages, lowered, reasons: r },
      };
    };
    const withPeriods = (periods: P[]) => ({ ...site('S01', 'triagehub', '2026-08-01'), periods });

    it('gives this period and the whole time on TriageHub, with the reasons most used first', () => {
      const row = loweringRow(
        withPeriods([
          period(0, 'control', 'past', 90, { other: 9 }),
          period(1, 'triagehub', 'past', 100, { wrong_reading: 2, remeasured_normal: 4 }),
          period(2, 'triagehub', 'current', 50, { wrong_reading: 3, clinical_judgement: 1 }),
          period(3, 'triagehub', 'planned', 0),
        ]),
        2,
      );
      expect(row.onTriageHub).toBe(true);
      expect(row.thisPeriod).toEqual({ rate: '8%', detail: '4 of 50' });
      expect(row.sinceSwitch).toEqual({ rate: '7%', detail: '10 of 150' });
      // Control periods are not part of it: their triages were not made in TriageHub.
      expect(row.reasons).toEqual([
        { code: 'wrong_reading', label: 'Wrong reading', count: 5 },
        { code: 'remeasured_normal', label: 'Re-measured: now normal', count: 4 },
        { code: 'clinical_judgement', label: 'Clinical judgement', count: 1 },
      ]);
    });

    it('says so when a period has no triage yet, never 0%', () => {
      const row = loweringRow(withPeriods([period(0, 'triagehub', 'current', 0)]), 0);
      expect(row.thisPeriod).toEqual({ rate: '—', detail: 'no triages yet' });
      expect(row.reasons).toEqual([]);
    });

    it('shows a small rate as "<1%", never 0%, and groups thousands', () => {
      const row = loweringRow(
        withPeriods([period(0, 'triagehub', 'current', 300, { wrong_reading: 1 })]),
        0,
      );
      expect(row.thisPeriod).toEqual({ rate: '<1%', detail: '1 of 300' });
      const big = loweringRow(
        withPeriods([period(0, 'triagehub', 'current', 40000, { other: 1500 })]),
        0,
      );
      expect(big.thisPeriod).toEqual({ rate: '4%', detail: '1,500 of 40,000' });
    });

    it('has no figure for a site not yet on TriageHub, or not on it this period', () => {
      const control = loweringRow(withPeriods([period(0, 'control', 'current', 40)]), 0);
      expect(control.onTriageHub).toBe(false);
      const back = loweringRow(
        withPeriods([
          period(0, 'triagehub', 'past', 20, { other: 1 }),
          period(1, 'training', 'current', 5),
        ]),
        1,
      );
      expect(back.thisPeriod).toBeNull();
      expect(back.sinceSwitch).toEqual({ rate: '5%', detail: '1 of 20' });
    });
  });
});
