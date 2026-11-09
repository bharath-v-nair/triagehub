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

export interface GoldenCase {
  id: string;
  title: string;
  base: string;
  set?: Record<string, unknown>;
  omit?: string[];
  expect: Record<string, any>;
}
export interface Golden {
  bases: Record<string, Record<string, unknown>>;
  cases: GoldenCase[];
}

/** One published rule version with its golden cases (ADR 0007: versions are immutable, so every version keeps its own cases). */
export interface Version {
  name: string;
  ruleSetJson: string;
  ruleSet: any;
  golden: Golden;
  inputsOf(c: GoldenCase): Record<string, unknown>;
  evaluate(inputs: unknown, definition?: string): any;
}

function version(name: string): Version {
  const ruleSetJson = read(`${name}/rule-set.json`);
  const golden = JSON.parse(read(`golden/${name}-cases.json`)) as Golden;
  return {
    name,
    ruleSetJson,
    ruleSet: JSON.parse(ruleSetJson),
    golden,
    inputsOf(c) {
      const inputs: Record<string, unknown> = { ...golden.bases[c.base], ...c.set };
      for (const key of c.omit ?? []) delete inputs[key];
      return inputs;
    },
    evaluate: (inputs, definition = ruleSetJson) => JSON.parse(triageRules.evaluate(definition, JSON.stringify(inputs))),
  };
}

export const versions = [version('v1'), version('v2')];
/** The latest version: the one sites roll out now. */
export const latest = versions[versions.length - 1];
export const [v1] = versions;

export const lint = (definition: unknown) => JSON.parse(triageRules.lint(JSON.stringify(definition))) as string[];
