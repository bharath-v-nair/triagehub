import golden from '../../../../../rules/golden/v1-cases.json';
import ruleSet from '../../../../../rules/v1/rule-set.json';
import { evaluate } from './rule-evaluator';

interface GoldenCase {
  id: string;
  base: string;
  set?: Record<string, unknown>;
  omit?: string[];
  expect: { suggestion: string };
}

describe('evaluate (the shared rules/ evaluator, run in the browser)', () => {
  it('gives every golden case its expected suggestion', () => {
    const bases = golden.bases as Record<string, Record<string, unknown>>;
    const cases = golden.cases as GoldenCase[];
    expect(cases.length).toBeGreaterThan(300);
    for (const c of cases) {
      const inputs: Record<string, unknown> = { ...bases[c.base], ...c.set };
      for (const key of c.omit ?? []) delete inputs[key];
      expect([c.id, evaluate(ruleSet, inputs).suggestion]).toEqual([c.id, c.expect.suggestion]);
    }
  });

  it('is incomplete, never a zone, when the rule version is broken', () => {
    expect(evaluate({ rules: 'not a list' }, golden.bases.adult).suggestion).toBe('incomplete');
    expect(evaluate(null, golden.bases.adult).suggestion).toBe('incomplete');
  });
});
