// N6: every list and dashboard, one request at a time, so the time is the query's and not the queue's. Run it on a database with
// a known amount of history. ROUNDS (default 30) requests per screen; the first two of each are left out (cold caches).
import http from 'k6/http';
import { check } from 'k6';
import { BASE, cookieHeader, signIn } from './lib.js';

const ROUNDS = Number(__ENV.ROUNDS || 30);
const SCREENS = [
  ['tablet', 'Nurse', ['board', 'board/retriage', 'board/attention', 'sync-conflicts']],
  ['laptop', 'Admin', ['ops/summary', 'ops/devices', 'overview/sites']],
  ['laptop', 'ClinicalArchitect', ['overview/triagers']],
  ['laptop', 'Analyst', ['research/queries', 'research/quality', 'research/quality/findings?check=late_entry']],
  ['laptop', 'Coordinator', ['trial/control']],
  ['desk', 'HospitalManager', ['research/site-queries']],
];
const LIMIT = { board: 500 };
const thresholds = { checks: ['rate==1'] }; // a refused or failed answer is fast, so it must fail the run
for (const [, , paths] of SCREENS) for (const p of paths) thresholds[`http_req_duration{screen:${p}}`] = [`p(95)<${LIMIT[p] || 2000}`];

export const options = { vus: 1, iterations: 1, thresholds, summaryTrendStats: ['med', 'p(95)', 'max', 'count'] };

export default function () {
  for (const [kind, role, paths] of SCREENS) {
    const jar = signIn(kind, role);
    for (const path of paths)
      for (let i = 0; i < ROUNDS + 2; i++) {
        const res = http.get(`${BASE}/api/v1/${path}`, { headers: { Cookie: cookieHeader(jar), 'X-User-Activity': '1' }, tags: { screen: i < 2 ? 'warm-up' : path }, timeout: '60s' });
        check(res, { [`${path} answers 200`]: (r) => r.status === 200 });
      }
  }
}
