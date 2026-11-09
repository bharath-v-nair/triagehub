import { describe, expect, it } from 'vitest';
import { versions } from './support';

// ADR 0015 B1/B2 and plan step 1.4: every rule fires somewhere; every numeric boundary is tested on both sides
// within the population the rule applies to; every numeric input has absent, null and 0 fixtures.
const bands: Record<string, [number, number]> = {
  adult: [216, Infinity], child_under_1: [0, 12], child_1_to_5: [12, 72], child_6_to_12: [72, 156], child_13_to_17: [156, 216],
};
function inPopulation(inputs: Record<string, any>, population: string) {
  if (population === 'all') return true;
  if (population === 'pregnant') return inputs.pregnancy === 'pregnant';
  const [lo, hi] = bands[population];
  return typeof inputs.ageMonths === 'number' && inputs.ageMonths >= lo && inputs.ageMonths < hi;
}
const valueOf = (inputs: Record<string, any>, name: string) =>
  name === 'ageYears' && typeof inputs.ageMonths === 'number' ? Math.floor(inputs.ageMonths / 12) : inputs[name];

/** (var, literal) pairs of every comparison with a number literal; arithmetic operands are checked by explicit cases. */
function literals(node: any, out: [string, number][] = []): [string, number][] {
  if (Array.isArray(node)) node.forEach((n) => literals(n, out));
  else if (node && typeof node === 'object') {
    const [op] = Object.keys(node);
    const args = node[op];
    if (['<', '<=', '>', '>=', '==='].includes(op) && Array.isArray(args) && args[0]?.var && typeof args[1] === 'number') out.push([args[0].var, args[1]]);
    else if (op !== 'var' && op !== '+' && op !== '*') literals(args, out);
  }
  return out;
}

describe.each(versions.map((v) => [v.name, v] as const))('golden case coverage, rule version %s', (version, { golden, inputsOf, evaluate, ruleSet }) => {
  const cases = golden.cases.map((c) => ({ c, inputs: inputsOf(c), result: evaluate(inputsOf(c)) }));

  it('every rule fires in at least one case', () => {
    const seen = new Set(cases.flatMap(({ result }) => [...result.firedRules, ...result.screenItems, ...result.alerts]));
    expect(ruleSet.rules.map((r: any) => r.id).filter((id: string) => !seen.has(id))).toEqual([]);
  });

  it('every numeric boundary is tested below, at and above, in the population the rule applies to', () => {
    const conditions = [
      ...ruleSet.rules.map((r: any) => ({ where: r.id, appliesTo: r.appliesTo, condition: r.condition })),
      ...ruleSet.requiredInputs.filter((q: any) => q.when).map((q: any) => ({ where: `required ${q.id}`, appliesTo: 'all', condition: q.when })),
    ];
    const gaps: string[] = [];
    for (const { where, appliesTo, condition } of conditions) {
      for (const [name, n] of literals(condition)) {
        const population = name === 'ageMonths' || name === 'ageYears' ? 'all' : appliesTo;
        const values = new Set(cases.filter(({ inputs }) => inPopulation(inputs, population)).map(({ inputs }) => valueOf(inputs, name)));
        for (const v of [n - 1, n, n + 1]) if (!values.has(v)) gaps.push(`${where}: ${name} = ${v}`);
      }
    }
    expect(gaps).toEqual([]);
  });

  it('every numeric input has absent, explicit null and 0 fixtures', () => {
    const gaps: string[] = [];
    for (const [name, type] of Object.entries(ruleSet.inputs)) {
      if (!['integer', 'number'].includes((type as any)?.type)) continue;
      if (!golden.cases.some((c) => c.omit?.includes(name) || (c.base === 'empty' && !(c.set && name in c.set)))) gaps.push(`${name} absent`);
      if (!golden.cases.some((c) => c.set && name in c.set && c.set[name] === null)) gaps.push(`${name} null`);
      if (!golden.cases.some((c) => inputsOf(c)[name] === 0)) gaps.push(`${name} 0`);
    }
    expect(gaps).toEqual([]);
  });

  // From rule version 2 (step R1); version 1 is published and its cases stay as they were.
  it.skipIf(version === 'v1')('every yes/no and answer input has absent, explicit null and every "not known" answer (step R1)', () => {
    const gaps: string[] = [];
    for (const [input, type] of Object.entries(ruleSet.inputs) as [string, any][]) {
      if (type !== 'boolean' && type?.type !== 'enum') continue;
      if (!golden.cases.some((c) => c.omit?.includes(input) || (c.base === 'empty' && !(c.set && input in c.set)))) gaps.push(`${input} absent`);
      if (!golden.cases.some((c) => c.set && input in c.set && c.set[input] === null)) gaps.push(`${input} null`);
      for (const unknown of type?.unknown ?? []) if (!golden.cases.some((c) => inputsOf(c)[input] === unknown)) gaps.push(`${input} ${unknown}`);
    }
    expect(gaps).toEqual([]);
  });

  it('has child cases in every band and pregnancy cases for every pregnancy gap fill', () => {
    for (const population of ['child_under_1', 'child_1_to_5', 'child_6_to_12', 'child_13_to_17', 'pregnant']) {
      const ids = ruleSet.rules.filter((r: any) => r.appliesTo === population).map((r: any) => r.id);
      const fired = new Set(cases.filter(({ inputs }) => inPopulation(inputs, population)).flatMap(({ result }) => [...result.firedRules, ...result.alerts]));
      expect(ids.filter((id: string) => !fired.has(id)), population).toEqual([]);
    }
  });
});
