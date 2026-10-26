import { createHash } from 'node:crypto';
import { readFileSync } from 'node:fs';
import jsonLogic from 'json-logic-js';

// The browser host: npm json-logic-js plus the shared evaluator file, as the web app loads them.
(globalThis as any).jsonLogic = jsonLogic;
await import('../src/evaluator.js');

export const triageRules = (globalThis as any).triageRules as {
  evaluate(definitionJson: string, inputsJson: string): string;
  lint(definitionJson: string): string;
};

const root = new URL('..', import.meta.url);
export const read = (path: string) => readFileSync(new URL(path, root), 'utf8');
export const sha256 = (path: string) => createHash('sha256').update(readFileSync(new URL(path, root))).digest('hex');

export const ruleSetJson = read('v1/rule-set.json');
export const ruleSet = JSON.parse(ruleSetJson);

export interface GoldenCase {
  id: string;
  title: string;
  base: string;
  set?: Record<string, unknown>;
  omit?: string[];
  expect: Record<string, any>;
}
export const golden = JSON.parse(read('golden/v1-cases.json')) as { bases: Record<string, Record<string, unknown>>; cases: GoldenCase[] };

export function inputsOf(c: GoldenCase): Record<string, unknown> {
  const inputs: Record<string, unknown> = { ...golden.bases[c.base], ...c.set };
  for (const key of c.omit ?? []) delete inputs[key];
  return inputs;
}

export const evaluate = (inputs: unknown, definition = ruleSetJson) => JSON.parse(triageRules.evaluate(definition, JSON.stringify(inputs)));
export const lint = (definition: unknown) => JSON.parse(triageRules.lint(JSON.stringify(definition))) as string[];
