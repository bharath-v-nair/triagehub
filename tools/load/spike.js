// N4: a calm base of 25 req/s, then a sudden 5x burst for 2 minutes (the busiest site in a festival crowd), then back.
import { signIn, oneIteration, allThresholds } from './lib.js';

export const options = {
  scenarios: {
    spike: {
      executor: 'ramping-arrival-rate', startRate: 25, timeUnit: '1s', preAllocatedVUs: 50, maxVUs: 400,
      stages: [{ target: 25, duration: '1m' }, { target: 125, duration: '10s' }, { target: 125, duration: '2m' }, { target: 25, duration: '10s' }, { target: 25, duration: '1m' }],
    },
  },
  thresholds: allThresholds({ 'http_req_duration{type:write}': ['p(95)<1000'], 'http_req_duration{type:read}': ['p(95)<1000'] }),
};

export function setup() { return { jar: signIn('tablet', 'Nurse') }; }
export default function (data) { oneIteration(data.jar); }
