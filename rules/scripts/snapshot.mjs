// Writes golden/v1-results.json: the browser evaluator's exact output string for every golden case.
// Both test suites compare their host's output with this file byte for byte. Re-run only after a reviewed rule change.
import { readFileSync, writeFileSync } from 'node:fs';
import jsonLogic from 'json-logic-js';

globalThis.jsonLogic = jsonLogic;
await import('../src/evaluator.js');
const read = (path) => readFileSync(new URL(`../${path}`, import.meta.url), 'utf8');
const definition = read('v1/rule-set.json');
const golden = JSON.parse(read('golden/v1-cases.json'));
const results = golden.cases.map((c) => {
  const inputs = { ...golden.bases[c.base], ...c.set };
  for (const key of c.omit ?? []) delete inputs[key];
  return { id: c.id, result: globalThis.triageRules.evaluate(definition, JSON.stringify(inputs)) };
});
writeFileSync(new URL('../golden/v1-results.json', import.meta.url), '[\n' + results.map((r) => '  ' + JSON.stringify(r)).join(',\n') + '\n]\n');
console.log(`${results.length} results written`);
