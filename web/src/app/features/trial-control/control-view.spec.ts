import {
  type Control,
  type SiteSwitch,
  changeText,
  dayText,
  driftText,
  timeline,
} from './control-view';

const site = (o: Partial<SiteSwitch> = {}): SiteSwitch => ({
  siteId: 'a',
  code: 'S01',
  name: 'Trial site S01',
  lockedPlan: '2026-08-01',
  planNow: '2026-08-01',
  switchedOn: null,
  state: 'control',
  daysFromPlan: 0,
  ...o,
});

describe('trial control view', () => {
  it.each([
    [{ daysFromPlan: 0 }, 'On the locked plan'],
    [{ daysFromPlan: 1 }, '1 day after the locked plan'],
    [{ daysFromPlan: -3 }, '3 days before the locked plan'],
    [
      { state: 'due', planNow: '2026-08-04', daysFromPlan: 7 },
      '4 days past the planned day, not recorded',
    ],
    [{ state: 'due', planNow: '2026-08-08', daysFromPlan: 7 }, 'Planned for today, not recorded'],
    [{ daysFromPlan: null }, ''],
  ] as const)('drift %j reads "%s"', (patch, text) =>
    expect(driftText(site(patch), '2026-08-08')).toBe(text),
  );

  it('a day is shown as written, in any time zone', () =>
    expect(dayText('2026-12-28')).toBe('28 Dec 2026'));

  it('puts every site on one time axis, and marks a moved plan', () => {
    const c: Control = {
      today: '2026-09-15',
      canChange: true,
      changes: [],
      sites: [
        site({ switchedOn: '2026-08-03' }),
        site({ siteId: 'b', lockedPlan: '2026-09-30', planNow: '2026-10-07' }),
        site({ siteId: 'c', lockedPlan: null, planNow: null, state: 'unplanned' }),
      ],
    };
    const t = timeline(c);
    expect(t.months.map((m) => m.label)).toEqual(['Aug', 'Sep', 'Oct']);
    expect(t.months[0].at).toBe(0);
    const [a, b] = [t.rows.get('a')!, t.rows.get('b')!];
    expect(a.locked).toBe(0);
    expect(a.actual!).toBeGreaterThan(a.locked);
    expect(t.today).toBeLessThan(b.locked);
    expect(b.moved).toBe(true);
    expect(b.now).toBeLessThan(100);
    expect(t.rows.has('c')).toBe(false);
  });

  it('says what a change asks for', () => {
    const change = { kind: 'plan', fromDate: '2027-01-27', toDate: '2027-02-03' } as Parameters<
      typeof changeText
    >[0];
    expect(changeText(change)).toBe('Move the planned switch from 27 Jan 2027 to 3 Feb 2027');
    expect(changeText({ ...change, kind: 'actual', fromDate: null })).toBe(
      'Record the actual switch on 3 Feb 2027',
    );
  });
});
