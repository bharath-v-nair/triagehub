// N5: steady planned peak for a long time (default 2 h). It compares the first and the last quarter of an hour, so a slow leak
// shows as a slower end. Run sample.sh next to it
// (memory, database connections) and close.sh (without it the open board grows, and the end is slower for that reason).
import { signIn, oneIteration, allThresholds } from './lib.js';
import exec from 'k6/execution';

const MINUTES = Number(__ENV.MINUTES || 120);
const EDGE = Math.min(15, MINUTES / 4);

export const options = {
  scenarios: {
    soak: { executor: 'constant-arrival-rate', rate: 25, timeUnit: '1s', duration: `${MINUTES}m`, preAllocatedVUs: 20, maxVUs: 100 },
  },
  thresholds: allThresholds({
    dropped_iterations: ['count<100'],
    // Always true: they make k6 print these parts. handleSummary compares them.
    'http_req_duration{type:read,part:first}': ['p(95)>0'],
    'http_req_duration{type:read,part:last}': ['p(95)>0'],
    'http_req_duration{type:write,part:first}': ['p(95)>0'],
    'http_req_duration{type:write,part:last}': ['p(95)>0'],
  }),
};

export function setup() { return { jar: signIn('tablet', 'Nurse'), start: Date.now() }; }
// The end may be at most a quarter slower than the start, plus 20 ms for noise.
export function handleSummary(data) {
  const lines = ['read', 'write'].map((type) => {
    const p95 = (part) => data.metrics[`http_req_duration{type:${type},part:${part}}`].values['p(95)'];
    const [first, last] = [p95('first'), p95('last')];
    return `${type}: p95 first ${first.toFixed(0)} ms, last ${last.toFixed(0)} ms: ${last <= first * 1.25 + 20 ? 'stable' : 'SLOWER'}`;
  });
  const { http_reqs, http_req_failed, dropped_iterations } = data.metrics;
  lines.push(`requests ${http_reqs.values.count}, failed ${http_req_failed.values.passes}, iterations not started ${dropped_iterations ? dropped_iterations.values.count : 0}`);
  return { stdout: `${lines.join('\n')}\n`, ...(__ENV.OUT ? { [__ENV.OUT]: JSON.stringify(data) } : {}) };
}

export default function (data) {
  const minute = (Date.now() - data.start) / 60000;
  exec.vu.metrics.tags.part = minute < EDGE ? 'first' : minute > MINUTES - EDGE ? 'last' : 'middle';
  oneIteration(data.jar);
}
