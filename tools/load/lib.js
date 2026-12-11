// Shared helpers for the TriageHub k6 profiles. Local stack only: it uses the Development sign-in shortcuts (/api/v1/dev/*).
import http from 'k6/http';
import { check, fail } from 'k6';

// UUIDv7 (the API requires version 7 for ids and Idempotency-Key): 48-bit millisecond time, then random bits.
function hex(n, len) { let out = ''; for (let i = 0; i < len; i++) out += Math.floor(Math.random() * 16).toString(16); return out.slice(0, n); }
function uuidv7() {
  const t = Date.now().toString(16).padStart(12, '0');
  const variant = (8 + Math.floor(Math.random() * 4)).toString(16);
  return `${t.slice(0, 8)}-${t.slice(8)}-7${hex(3, 3)}-${variant}${hex(3, 3)}-${hex(12, 12)}`;
}
const uuidv4 = uuidv7;

export const BASE = __ENV.BASE_URL || 'http://localhost:18080';
const HOST = BASE.replace(/^https?:\/\//, '');
if (!/^(localhost|127\.0\.0\.1|host\.docker\.internal)(:\d+)?$/.test(HOST)) {
  throw new Error('Load tests run against a local stack only (got ' + BASE + ')');
}
export const RULE_V1 = '01930000-0010-7000-8000-000000000001'; // rules.rule_version seeded by deploy/db/seed/dev-seed.sql

// Secure cookies are not sent over plain http by k6's jar, so cookies are kept by hand and sent as one header.
function cookiesFrom(res, jar) {
  for (const [name, list] of Object.entries(res.cookies)) jar[name] = list[0].value;
}
export function cookieHeader(jar) {
  return Object.entries(jar).map(([k, v]) => `${k}=${v}`).join('; ');
}

// One device + one signed-in staff member. Returns the cookie jar.
export function signIn(kind, role) {
  const jar = {};
  const json = { 'Content-Type': 'application/json' };
  cookiesFrom(http.get(`${BASE}/api/v1/dev/info`), jar); // first API response hands out the XSRF cookie
  const post = (path, body) => {
    const res = http.post(`${BASE}/api/v1/${path}`, JSON.stringify(body), {
      headers: { ...json, Cookie: cookieHeader(jar), 'X-XSRF-TOKEN': jar['__Host-th_xsrf'] },
    });
    cookiesFrom(res, jar);
    return res;
  };
  if (!check(post('dev/device', { kind }), { 'device enrolled': (r) => r.status === 201 })) fail('device enrol failed');
  if (!check(post('dev/session', { role }), { 'signed in': (r) => r.status === 201 })) fail('sign-in failed');
  return jar;
}

export function get(jar, path, name) {
  return http.get(`${BASE}/api/v1/${path}`, {
    headers: { Cookie: cookieHeader(jar), 'X-User-Activity': '1' },
    tags: { type: 'read', name },
  });
}

export function post(jar, path, body, name) {
  return http.post(`${BASE}/api/v1/${path}`, JSON.stringify(body), {
    headers: {
      'Content-Type': 'application/json', Cookie: cookieHeader(jar), 'X-XSRF-TOKEN': jar['__Host-th_xsrf'],
      'Idempotency-Key': uuidv4(), 'X-User-Activity': '1',
    },
    tags: { type: 'write', name },
  });
}

// One arrival's life, shaped like the integration tests: register (write), triage (write).
export function registerAndTriage(jar) {
  const arrivalId = uuidv4();
  const reg = post(jar, 'arrivals', {
    arrivalId, modeOfArrival: 'walk_in',
    newPatient: { name: 'Load' + arrivalId.replace(/-/g, '').slice(0, 8), sex: 'female', ageEstimateYears: 42, phone: '00000 91234', address: 'Synthetic Lane, Thiruvananthapuram' },
  }, 'POST /arrivals');
  check(reg, { 'registered': (r) => r.status === 201 || r.status === 200 });
  const tri = post(jar, `arrivals/${arrivalId}/triages`, {
    performedAt: new Date().toISOString(), ruleVersionId: RULE_V1, suggestedZone: 'green', confirmedZone: 'green', firedRules: [],
    inputs: { ageMonths: 360, sex: 'male', pregnancy: null, airway: 'patent', stridor: false, respiratoryRate: 16, spo2: 98, heartRate: 80, systolicBp: 120,
      diastolicBp: 80, avpu: 'alert', gcs: 15, cervicalSpine: 'no', noPulse: false, singleBreathCount: null, grbsMgDl: null, fetalHeartRate: null,
      burnBsaPercent: null, fallStairs: null, fallHeightMultiple: null, complaints: ['fever'], injuries: [], mechanism: [], temperatureC: 38.4 },
  }, 'POST /triages');
  check(tri, { 'triaged': (r) => r.status === 201 || r.status === 200 });
}

// One iteration = one "arrival's worth" of traffic: about 12% of iterations are a register + triage (two writes), the rest are board reads (planning model, docs/nfr.md).
export function oneIteration(jar) {
  const roll = Math.random();
  if (roll < 0.12) registerAndTriage(jar); // 2 writes
  else if (roll < 0.70) get(jar, 'board', 'GET /board');
  else get(jar, 'board/attention', 'GET /board/attention');
}

export function allThresholds(extra = {}) {
  return {
    http_req_failed: ['rate<0.01'],
    'http_req_duration{type:write}': ['p(95)<300', 'p(99)<800'],
    'http_req_duration{type:read}': ['p(95)<500'],
    ...extra,
  };
}
