import { describe, expect, it } from 'vitest';
import { latest, lint, versions } from './support';

const { ruleSet } = latest;

const guard = (x: string) => ({ '!==': [{ var: x }, null] });
const withCondition = (condition: unknown) => ({ ...ruleSet, rules: [{ ...ruleSet.rules[0], condition }] });

describe('null-guard linter (ADR 0015 B1)', () => {
  it.each(versions.map((v) => [v.name, v.ruleSet] as const))('passes rule version %s', (_, def) => expect(lint(def)).toEqual([]));

  it.each([
    ['an unguarded comparison', { '<': [{ var: 'spo2' }, 95] }, /without a preceding !== null guard/],
    ['a guard after the comparison', { and: [{ '<': [{ var: 'spo2' }, 95] }, guard('spo2')] }, /without a preceding/],
    ['a guard on another input', { and: [guard('heartRate'), { '<': [{ var: 'spo2' }, 95] }] }, /on spo2 without/],
    ['a guard inside or does not cover a sibling', { or: [guard('spo2'), { '<': [{ var: 'spo2' }, 95] }] }, /without a preceding/],
    ['unguarded numeric equality', { '===': [{ var: 'spo2' }, 95] }, /without a preceding/],
    ['unguarded arithmetic', { and: [guard('systolicBp'), { '<': [{ var: 'systolicBp' }, { '+': [70, { var: 'ageYears' }] }] }] }, /on ageYears without/],
    ['loose equality', { '==': [{ var: 'airway' }, 'patent'] }, /operator == is not allowed/],
    ['if', { if: [true, true, false] }, /operator if is not allowed/],
    ['a truthiness test on a var', { and: [{ var: 'stridor' }] }, /truthiness/],
    ['a truthiness test with !', { '!': { var: 'stridor' } }, /truthiness/],
    ['an unknown input', { '===': [{ var: 'glucoseMmolL' }, null] }, /unknown input "glucoseMmolL"/],
    ['! (true when the guarded test is false, e.g. missing)', { '!': { and: [guard('spo2'), { '>=': [{ var: 'spo2' }, 95] }] } }, /! is not allowed/],
    ['=== null', { '===': [{ var: 'spo2' }, null] }, /can hold for a missing value/],
    ['!== a literal', { '!==': [{ var: 'airway' }, 'patent'] }, /can hold for a missing value/],
    ['! in', { '!': { in: ['chest_pain', { var: 'complaints' }] } }, /! is not allowed/],
    ['var against var', { '===': [{ var: 'spo2' }, { var: 'gcs' }] }, /one literal only/],
    ['in on a string input (substring match)', { in: ['male', { var: 'sex' }] }, /in needs a string and a list input/],
    ['var with a default', { '===': [{ var: ['airway', 'patent'] }, 'patent'] }, /unknown input/],
    ['three-operand between', { and: [guard('gcs'), { '<': [12, { var: 'gcs' }, 15] }] }, /takes two operands/],
  ])('rejects %s', (_, condition, message) => {
    expect(lint(withCondition(condition)).join('\n')).toMatch(message);
  });

  describe('an answer read as missing (step R1: cervical spine "not assessed")', () => {
    const answer = { '===': [{ var: 'cervicalSpine' }, 'suspected'] };
    it('allows a declared value', () => expect(lint(withCondition(answer))).toEqual([]));
    it.each([
      ['the "not known" answer', { '===': [{ var: 'cervicalSpine' }, 'not_assessed'] }, /"not_assessed" is read as missing/],
      ['a value the input does not have', { '===': [{ var: 'cervicalSpine' }, 'yes'] }, /"yes" is not a value of the input/],
      ['the "not known" answer inside in', { in: [{ var: 'cervicalSpine' }, ['suspected', 'not_assessed']] }, /"not_assessed" is read as missing/],
    ])('rejects a rule on %s', (_, condition, message) => {
      expect(lint(withCondition(condition)).join('\n')).toMatch(message);
    });
  });

  it('rejects a condition that holds when every input is missing (backstop)', () => {
    expect(lint(withCondition({ '<': [{ '+': [1, 2] }, 5] })).join('\n')).toMatch(/fires when every input is missing/);
    expect(lint(withCondition({ in: [{ var: 'airway' }, ['threatened']] }))).toEqual([]);
  });

  describe('missing age uses adult limits (step 1.4b)', () => {
    const ageNull = { '===': [{ var: 'ageMonths' }, null] };
    const adultBand = { and: [guard('ageMonths'), { '>=': [{ var: 'ageMonths' }, 216] }] };
    const spo2Low = { and: [guard('spo2'), { '<': [{ var: 'spo2' }, 95] }] };
    const alertRule = (condition: unknown) => ({ ...ruleSet, rules: [{ ...ruleSet.rules[0], effect: 'alert', zone: null, condition }] });

    it('allows the adult guard "age is null or >= 216" in front of a guarded check', () => {
      expect(lint(withCondition({ and: [{ or: [ageNull, adultBand] }, spo2Low] }))).toEqual([]);
    });
    it.each([
      ['a zone rule that holds when age alone is missing', ageNull],
      ['age null or a vital check', { or: [ageNull, spo2Low] }],
      ['age null or a child band', { and: [{ or: [ageNull, { and: [guard('ageMonths'), { '<': [{ var: 'ageMonths' }, 12] }] }] }, spo2Low] }],
      ['age null on another input', { and: [{ or: [{ '===': [{ var: 'spo2' }, null] }, adultBand] }, spo2Low] }],
    ])('rejects %s', (_, condition) => {
      expect(lint(withCondition(condition)).join('\n')).toMatch(/can hold for a missing value|fires when every input is missing/);
    });
    it('lets an alert (never sets the zone) test for a missing age', () => {
      expect(lint(alertRule(ageNull))).toEqual([]);
    });
  });

  it('rejects bad rule metadata', () => {
    const rule = ruleSet.rules[0];
    expect(lint({ ...ruleSet, rules: [rule, rule] }).join('\n')).toMatch(/duplicate id/);
    expect(lint({ ...ruleSet, rules: [{ ...rule, zone: 'black' }] }).join('\n')).toMatch(/bad zone/);
    expect(lint({ ...ruleSet, rules: [{ ...rule, effect: 'lower' }] }).join('\n')).toMatch(/effect must be/);
  });

  it('lints required-input conditions too', () => {
    const requiredInputs = [{ id: 'x', anyOf: ['spo2'], when: { '>': [{ var: 'ageMonths' }, 1] } }];
    expect(lint({ ...ruleSet, requiredInputs }).join('\n')).toMatch(/required input x: > on ageMonths/);
  });
});
