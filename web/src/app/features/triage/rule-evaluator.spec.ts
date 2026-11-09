import golden1 from '../../../../../rules/golden/v1-cases.json';
import golden2 from '../../../../../rules/golden/v2-cases.json';
import ruleSet1 from '../../../../../rules/v1/rule-set.json';
import ruleSet2 from '../../../../../rules/v2/rule-set.json';
import { evaluate } from './rule-evaluator';

interface GoldenCase {
  id: string;
  base: string;
  set?: Record<string, unknown>;
  omit?: string[];
  expect: { suggestion: string; alerts?: string[] };
}
interface Golden {
  bases: Record<string, Record<string, unknown>>;
  cases: unknown[];
}

const versions: [string, unknown, Golden][] = [
  ['v1', ruleSet1, golden1 as Golden],
  ['v2', ruleSet2, golden2 as Golden],
];

describe('evaluate (the shared rules/ evaluator, run in the browser)', () => {
  it.each(versions)(
    'gives every golden case of rule version %s its expected suggestion and alerts',
    (_, ruleSet, golden) => {
      const cases = golden.cases as GoldenCase[];
      expect(cases.length).toBeGreaterThan(300);
      for (const c of cases) {
        const inputs: Record<string, unknown> = { ...golden.bases[c.base], ...c.set };
        for (const key of c.omit ?? []) delete inputs[key];
        const result = evaluate(ruleSet, inputs);
        expect([c.id, result.suggestion]).toEqual([c.id, c.expect.suggestion]);
        if (c.expect.alerts)
          expect([c.id, [...result.alerts].sort()]).toEqual([c.id, c.expect.alerts]);
      }
    },
  );

  it('is incomplete, never a zone, when the rule version is broken', () => {
    expect(evaluate({ rules: 'not a list' }, golden1.bases.adult).suggestion).toBe('incomplete');
    expect(evaluate(null, golden1.bases.adult).suggestion).toBe('incomplete');
  });
});
