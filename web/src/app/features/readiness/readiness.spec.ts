import {
  type Fact,
  type SiteReadiness,
  factSummary,
  inOrder,
  openFacts,
  outOfDate,
} from './readiness';

const line = (ok: boolean) => ({ what: 'x', ok, detail: 'y' });
const fact = (kind: Fact['kind'], ...oks: boolean[]): Fact => ({
  kind,
  ok: oks.length > 0 && oks.every(Boolean),
  lines: oks.map(line),
});
const site = (code: string, over: Partial<SiteReadiness> = {}): SiteReadiness => ({
  siteId: code,
  code,
  name: code,
  planNow: null,
  switchedOn: null,
  facts: [],
  decision: null,
  ...over,
});

describe('site readiness', () => {
  it('says what is still open, and never "done" for an empty list', () => {
    expect(factSummary(fact('people', true, true))).toBe('Done');
    expect(factSummary(fact('training', true, false, false))).toBe('2 people still to train');
    expect(factSummary(fact('network'))).toBe('No device to check yet');
    expect(openFacts(site('S01', { facts: [fact('people', true), fact('network')] }))).toEqual([
      'network',
    ]);
  });

  it('puts the hospital that switches next on top and the switched ones last', () => {
    const order = inOrder([
      site('S01', { switchedOn: '2026-10-01', planNow: '2026-10-01' }),
      site('S02'),
      site('S03', { planNow: '2027-03-01' }),
      site('S04', { planNow: '2027-01-15' }),
    ]).map((s) => s.code);
    expect(order).toEqual(['S04', 'S03', 'S02', 'S01']);
  });

  it('marks a "ready" when a fact opened after it was recorded, not one that was open then', () => {
    const decision = {
      ready: true,
      openFacts: ['devices'],
      note: 'n',
      by: 'A',
      at: '2026-12-01T00:00:00Z',
    };
    expect(outOfDate(site('S01', { decision, facts: [fact('devices', false)] }))).toBe(false);
    expect(outOfDate(site('S01', { decision, facts: [fact('training', false)] }))).toBe(true);
    expect(
      outOfDate(site('S01', { decision: { ...decision, ready: false }, facts: [fact('people')] })),
    ).toBe(false);
  });
});
