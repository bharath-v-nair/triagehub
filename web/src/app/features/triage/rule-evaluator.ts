// The one rule evaluator (ADR 0007, ADR 0015 B1): the same files the server runs in Jint, imported from rules/ unchanged.
// json-logic-js 2.0.5 from npm is byte-identical to rules/vendor/json-logic.js (checked in rules/test/bundle.test.ts).
import jsonLogic from 'json-logic-js';
import '../../../../../rules/src/evaluator.js';

export type Suggestion = 'red' | 'yellow' | 'green' | 'incomplete';

export interface Evaluation {
  suggestion: Suggestion;
  firedRules: string[];
  screenItems: string[];
  alerts: string[];
  missingInputs: string[];
  invalidInputs: string[];
}

interface RulesGlobal {
  jsonLogic?: unknown;
  triageRules?: {
    evaluate(definitionJson: string, inputsJson: string): string;
    evaluateAll(definitionJson: string, inputsListJson: string): string;
  };
}

/**
 * Runs the server's rule version on the inputs. A version that fails lint or an evaluator error is "incomplete", never
 * a less urgent zone (CONTRIBUTING.md fail safe): the nurse then chooses the zone with a reason.
 */
export function evaluate(ruleVersion: unknown, inputs: Record<string, unknown>): Evaluation {
  const root = globalThis as RulesGlobal;
  root.jsonLogic ??= jsonLogic;
  try {
    const out = JSON.parse(
      root.triageRules!.evaluate(JSON.stringify(ruleVersion), JSON.stringify(inputs)),
    );
    const ok =
      ['red', 'yellow', 'green', 'incomplete'].includes(out?.suggestion) &&
      ['firedRules', 'screenItems', 'alerts', 'missingInputs', 'invalidInputs'].every((k) =>
        Array.isArray(out[k]),
      );
    if (!ok) throw new Error('Unexpected evaluator result');
    return out as Evaluation;
  } catch {
    return {
      suggestion: 'incomplete',
      firedRules: [],
      screenItems: [],
      alerts: [],
      missingInputs: [],
      invalidInputs: ['ruleVersion'],
    };
  }
}

/** Many inputs against one version, for the golden cases (ADR 0035). Throws when the version fails lint: no result is no pass. */
export function evaluateAll(ruleVersion: unknown, inputs: readonly unknown[]): Evaluation[] {
  const root = globalThis as RulesGlobal;
  root.jsonLogic ??= jsonLogic;
  return JSON.parse(
    root.triageRules!.evaluateAll(JSON.stringify(ruleVersion), JSON.stringify(inputs)),
  ) as Evaluation[];
}
