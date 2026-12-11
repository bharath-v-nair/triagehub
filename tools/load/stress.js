// N3: ramp the arrival rate until it breaks. Thresholds abort the run at the first failing second, so the output names the breaking point.
import { signIn, oneIteration } from './lib.js';

export const options = {
  scenarios: {
    stress: {
      executor: 'ramping-arrival-rate', startRate: 25, timeUnit: '1s', preAllocatedVUs: 100, maxVUs: 600,
      stages: [{ target: 100, duration: '1m' }, { target: 250, duration: '2m' }, { target: 400, duration: '2m' }, { target: 600, duration: '2m' }],
    },
  },
  thresholds: {
    http_req_failed: [{ threshold: 'rate<0.01', abortOnFail: true, delayAbortEval: '20s' }],
    http_req_duration: [{ threshold: 'p(95)<1000', abortOnFail: true, delayAbortEval: '20s' }],
  },
};

export function setup() { return { jar: signIn('tablet', 'Nurse') }; }
export default function (data) { oneIteration(data.jar); }
