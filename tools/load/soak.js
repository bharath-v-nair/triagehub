// N5: steady planned peak for a long time (default 2 h). It compares the first and the last quarter of an hour, so a slow leak
// shows as a slower end. sample.sh runs next to it and writes memory and database connections down.
import { signIn, oneIteration, allThresholds } from './lib.js';
import exec from 'k6/execution';

const MINUTES = Number(__ENV.MINUTES || 120);
const EDGE = Math.min(15, MINUTES / 4);

export const options = {
  scenarios: {
    soak: { executor: 'constant-arrival-rate', rate: 25, timeUnit: '1s', duration: `${MINUTES}m`, preAllocatedVUs: 20, maxVUs: 100 },
  },
  thresholds: allThresholds({
    // Always true: they make k6 print these parts.
    'http_req_duration{type:read,part:first}': ['p(95)>0'],
    'http_req_duration{type:read,part:last}': ['p(95)>0'],
    'http_req_duration{type:write,part:first}': ['p(95)>0'],
    'http_req_duration{type:write,part:last}': ['p(95)>0'],
  }),
};

export function setup() { return { jar: signIn('tablet', 'Nurse'), start: Date.now() }; }
export default function (data) {
  const minute = (Date.now() - data.start) / 60000;
  exec.vu.metrics.tags.part = minute < EDGE ? 'first' : minute > MINUTES - EDGE ? 'last' : 'middle';
  oneIteration(data.jar);
}
