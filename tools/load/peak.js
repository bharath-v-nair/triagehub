// N1/N2: steady planned peak, 25 requests per second for 5 minutes (docs/nfr.md load model; the full N1 run is 30 minutes: DURATION=30m).
import { signIn, oneIteration, allThresholds } from './lib.js';

export const options = {
  scenarios: {
    peak: { executor: 'constant-arrival-rate', rate: 25, timeUnit: '1s', duration: __ENV.DURATION || '5m', preAllocatedVUs: 20, maxVUs: 100 },
  },
  thresholds: allThresholds(),
};

export function setup() { return { jar: signIn('tablet', 'Nurse') }; }
export default function (data) { oneIteration(data.jar); }
