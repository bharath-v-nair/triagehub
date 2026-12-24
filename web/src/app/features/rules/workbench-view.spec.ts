import golden from '../../../../../rules/golden/v2-cases.json';
import v2 from '../../../../../rules/v2/rule-set.json';
import {
  type Rule,
  type Version,
  accepted,
  compare,
  failures,
  labelFits,
  lessUrgent,
  limitName,
  markUntested,
} from './workbench-view';

const SPO2 = 'spo2_less_than_95_percent';

/** Version 2 as the server sends it; `spo2` moves the one limit this spec works on. */
function version(spo2 = 95): Version {
  const definition = structuredClone(v2) as unknown as { rules: Record<string, unknown>[] };
  const text = JSON.stringify(definition.rules.find((r) => r['id'] === SPO2)!['condition']);
  definition.rules.find((r) => r['id'] === SPO2)!['condition'] = JSON.parse(
    text.replace('{"<":[{"var":"spo2"},95]}', `{"<":[{"var":"spo2"},${spo2}]}`),
  );
  return {
    id: 'a',
    versionNo: 2,
    definition,
    rules: definition.rules.map((r) => ({
      ...(r as unknown as Rule),
      zone: (r['zone'] ?? null) as Rule['zone'],
      reason: null,
      limits: r['id'] === SPO2 ? [{ index: 0, input: 'spo2', operator: '<', value: spo2 }] : [],
    })),
    cases: golden.cases.map((c) => {
      const omit = 'omit' in c ? (c.omit as string[]) : [];
      const inputs = {
        ...(golden.bases as Record<string, object>)[c.base],
        ...('set' in c ? (c.set as object) : {}),
      };
      return {
        id: c.id,
        title: c.title,
        inputs: Object.fromEntries(Object.entries(inputs).filter(([k]) => !omit.includes(k))),
        suggestion: c.expect.suggestion as 'red',
        firedRules: c.expect.firedRules,
        screenItems: null,
        alerts: null,
        reason: null,
      };
    }),
  };
}

describe('rules workbench view', () => {
  it('runs every golden case green on the version they were written for', () =>
    expect(failures(version())).toEqual([]));

  it('a lower SpO2 limit turns cases red and says when a result is less urgent', () => {
    const red = failures(version(90));
    expect(red.length).toBeGreaterThan(0);
    expect(red.every((r) => r.gone.includes(SPO2))).toBe(true);
    expect(red.map((r) => r.lowered)).toEqual(
      [...red.map((r) => r.lowered)].sort((a, b) => Number(b) - Number(a)),
    );
  });

  it('rules that cannot run are never green', () => {
    const broken = { ...version(), definition: { rules: [] } };
    expect(() => failures(broken)).toThrow();
  });

  it('lists what changed, and nothing for the same version', () => {
    expect(compare(version(), version())).toEqual([]);
    const after = version(93);
    after.rules.find((r) => r.id === SPO2)!.reason = 'newer evidence';
    after.rules.find((r) => r.id === 'chest_pain')!.zone = 'yellow';
    expect(compare(version(), after)).toEqual([
      {
        id: SPO2,
        label: 'SpO2 <95%',
        facts: [{ name: 'SpO2 below', from: '95', to: '93' }],
        zone: null,
        reason: 'newer evidence',
        untested: false,
      },
      {
        id: 'chest_pain',
        label: '1. Chest Pain',
        facts: [],
        zone: { from: 'red', to: 'yellow' },
        reason: null,
        untested: false,
      },
    ]);
  });

  it('says when no golden case tests a change, for all green would hide it', () => {
    const marks = (spo2: number) => {
      const [before, after] = [version(), version(spo2)];
      return markUntested(compare(before, after), before, after).map((c) => c.untested);
    };
    expect(marks(93)).toEqual([false]);
    expect(marks(94.9)).toEqual([true]);
  });

  it.each([
    ['SpO2 <93%', 93, true],
    ['SpO2 below 93%', 93, true],
    ['SpO2 under 95%', 93, false],
    ['Low SpO2', 93, false],
    ['SpO2 <85%', 95, false],
  ] as const)('label "%s" with limit %d fits: %s', (label, value, fits) => {
    const rule = version().rules.find((r) => r.id === SPO2)!;
    expect(labelFits(rule, label, [value])).toBe(fits);
  });

  it('a rule only one side has is added or removed', () => {
    const less = version();
    less.rules = less.rules.filter((r) => r.id !== SPO2);
    expect(compare(less, version())[0].facts).toEqual([
      { name: 'Rule', from: 'not there', to: 'added' },
    ]);
    expect(compare(version(), less)[0].facts).toEqual([
      { name: 'Rule', from: 'there', to: 'removed' },
    ]);
  });

  it('shows the signer only results this version changed, the less urgent ones marked', () => {
    const after = version();
    Object.assign(after.cases[0], { suggestion: 'green', reason: 'why' });
    after.cases[1].reason = 'changed by an earlier version';
    const before = version();
    before.cases[1].reason = 'changed by an earlier version';
    before.cases[0].suggestion = 'red';
    expect(accepted(before, after)).toMatchObject([
      { id: before.cases[0].id, was: 'red', now: 'green', reason: 'why', lowered: true },
    ]);
  });

  it('incomplete stands between green and yellow', () => {
    expect(lessUrgent('yellow', 'incomplete')).toBe(true);
    expect(lessUrgent('green', 'incomplete')).toBe(false);
  });

  it('names a limit in words', () =>
    expect(limitName({ index: 0, input: 'gcs', operator: '<', value: 12 })).toBe('GCS below'));
});
