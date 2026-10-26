import { describe, expect, it } from 'vitest';
import { evaluate, read } from './support';

// Second-party check (ADR 0007, ADR 0015 B2): R15's independent cases, run through rule version 1.
// Every disagreement on the suggested zone is listed, with the reason, in golden/r15-comparison.json.
const r15 = JSON.parse(read('../docs/sources/independent-golden-cases.json')) as any[];
const comparison = JSON.parse(read('golden/r15-comparison.json')) as { disagreements: { id: string; r15: string; v1: string; why: string }[] };
const avpu: Record<string, string> = { A: 'alert', V: 'voice', P: 'pain', U: 'unresponsive' };

function toV1(inputs: any) {
  return {
    ...inputs,
    sex: inputs.sex === 'F' ? 'female' : inputs.sex === 'M' ? 'male' : inputs.sex,
    pregnancy: inputs.pregnancy === true ? 'pregnant' : inputs.pregnancy === false ? 'not_pregnant' : inputs.pregnancy,
    avpu: avpu[inputs.avpu] ?? inputs.avpu,
  };
}

describe('R15 comparison', () => {
  const documented = new Map(comparison.disagreements.map((d) => [d.id, d]));

  it.each(r15.map((c) => [`${c.id} ${c.title}`, c] as const))('%s', (_, c) => {
    const suggestion = evaluate(toV1(c.inputs)).suggestion;
    const known = documented.get(c.id);
    if (known) {
      expect([c.expectedSuggestion, suggestion]).toEqual([known.r15, known.v1]);
    } else {
      expect(suggestion).toBe(c.expectedSuggestion);
    }
  });

  it('lists only real disagreements', () => {
    expect(comparison.disagreements.every((d) => d.r15 !== d.v1 && r15.some((c) => c.id === d.id))).toBe(true);
  });
});
