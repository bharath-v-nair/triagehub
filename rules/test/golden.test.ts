import { describe, expect, it } from 'vitest';
import { read, triageRules, versions } from './support';

const sorted = (xs: string[]) => [...xs].sort();

describe.each(versions.map((v) => [v.name, v] as const))('golden cases, rule version %s (N30)', (name, v) => {
  const { golden, inputsOf, evaluate, ruleSetJson } = v;

  it.each(golden.cases.map((c) => [`${c.id} ${c.title}`, c] as const))('%s', (_, c) => {
    const result = evaluate(inputsOf(c));
    expect(result.suggestion).toBe(c.expect.suggestion);
    expect(sorted(result.firedRules)).toEqual(c.expect.firedRules);
    for (const key of ['screenItems', 'alerts', 'missingInputs', 'invalidInputs']) {
      if (key in c.expect) expect(sorted(result[key]), key).toEqual(c.expect[key]);
    }
  });

  it('matches the shared result snapshot byte for byte (the .NET host checks the same file)', () => {
    const snapshot = JSON.parse(read(`golden/${name}-results.json`)) as { id: string; result: string }[];
    const actual = golden.cases.map((c) => ({ id: c.id, result: triageRules.evaluate(ruleSetJson, JSON.stringify(inputsOf(c))) }));
    expect(actual).toEqual(snapshot);
  });

  it('treats an absent key, undefined and explicit null the same', () => {
    const base = inputsOf(golden.cases[0]);
    const { spo2, ...absent } = base;
    expect(evaluate(absent)).toEqual(evaluate({ ...base, spo2: null }));
    expect(triageRules.evaluate(ruleSetJson, JSON.stringify({ ...base, spo2: undefined }))).toBe(triageRules.evaluate(ruleSetJson, JSON.stringify(absent)));
  });

  it('never suggests Black', () => {
    const zones = new Set(golden.cases.map((c) => evaluate(inputsOf(c)).suggestion));
    expect([...zones].sort()).toEqual(['green', 'incomplete', 'red', 'yellow']);
  });

  it('refuses a rule version that fails lint', () => {
    const bad = JSON.parse(ruleSetJson);
    bad.rules[0].condition = { '<': [{ var: 'spo2' }, 95] };
    expect(() => evaluate({}, JSON.stringify(bad))).toThrow(/fails lint/);
  });
});
