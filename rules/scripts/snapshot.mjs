// Writes golden/<version>-results.json: the browser evaluator's exact output string for every golden case of a rule version.
// Both test suites compare their host's output with this file byte for byte. Re-run only after a reviewed rule change:
// `npm run snapshot -- v2`. A published version's file never changes (ADR 0007: versions are immutable).
import { readFileSync, writeFileSync } from 'node:fs';
import jsonLogic from 'json-logic-js';

globalThis.jsonLogic = jsonLogic;
await import('../src/evaluator.js');
const version = process.argv[2];
if (!/^v\d+$/.test(version ?? '')) throw new Error('usage: npm run snapshot -- v<N>');
const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const definition = read(`${version}/rule-set.json`);
const golden = JSON.parse(read(`golden/${version}-cases.json`));
const results = golden.cases.map((c) => {
  const inputs = { ...golden.bases[c.base], ...c.set };
  for (const key of c.omit ?? []) delete inputs[key];
  return { id: c.id, result: globalThis.triageRules.evaluate(definition, JSON.stringify(inputs)) };
});
writeFileSync(new URL(`../golden/${version}-results.json`, import.meta.url), '[\n' + results.map((r) => '  ' + JSON.stringify(r)).join(',\n') + '\n]\n');
console.log(`${results.length} results written to golden/${version}-results.json`);
