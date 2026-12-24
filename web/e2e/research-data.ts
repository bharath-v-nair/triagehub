import type { Page } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';

/** Data quality and data queries (ADR 0033) with made-up counts: a small server that keeps the queries it is sent. */

export const SITES = Array.from({ length: 7 }, (_, i) => ({
  siteId: `00000000-0000-7000-8000-00000000000${i + 1}`,
  code: `S0${i + 1}`,
}));
const CHECKS = [
  ['temperature_missing', 'missing', 'temperature_c', [9, 7, 12, 8, 6, 9, 8]],
  ['respiratory_rate_missing', 'missing', 'respiratory_rate', [1, 0, 3, 1, 2, 1, 1]],
  ['spo2_missing', 'missing', 'spo2', [8, 9, 7, 11, 6, 9, 8]],
  ['heart_rate_missing', 'missing', 'heart_rate', [9, 10, 8, 7, 12, 8, 9]],
  ['systolic_bp_missing', 'missing', 'systolic_bp', [6, 8, 7, 5, 9, 6, 7]],
  ['phone_reason_missing', 'missing', 'phone_reason', [4, 3, 6, 5, 2, 6, 4]],
  ['override_reason_missing', 'missing', 'override_reason', [5, 7, 4, 6, 8, 5, 5]],
  ['arrival_time_missing', 'missing', 'arrived_at', [2, 0, 1, 0, 3, 0, 1]],
  ['triage_time_missing', 'missing', 'triaged_at', [1, 0, 0, 2, 0, 0, 0]],
  ['paper_entries_differ', 'missing', 'paper_form', [0, 1, 0, 0, 0, 0, 0]],
  ['temperature_impossible', 'impossible', 'temperature_c', [0, 0, 0, 0, 0, 0, 0]],
  ['respiratory_rate_impossible', 'impossible', 'respiratory_rate', [0, 0, 0, 0, 0, 0, 0]],
  ['spo2_impossible', 'impossible', 'spo2', [6, 4, 7, 5, 8, 4, 6]],
  ['heart_rate_impossible', 'impossible', 'heart_rate', [0, 0, 0, 0, 0, 0, 0]],
  ['systolic_bp_impossible', 'impossible', 'systolic_bp', [0, 0, 0, 0, 0, 0, 0]],
  ['triage_before_arrival', 'impossible', 'triaged_at', [0, 0, 0, 0, 0, 0, 0]],
  ['late_entry', 'late', 'received_at', [7, 9, 24, 6, 3, 4, 3]],
  ['duplicate_registration', 'duplicate', 'arrived_at', [3, 2, 4, 3, 2, 4, 3]],
] as const;
const VALUE: Record<string, string> = { spo2_impossible: '970', late_entry: '185 min' };

interface Query {
  id: string;
  siteId: string;
  researchId: string;
  check: string;
  field: string;
  oldValue: string | null;
  question: string;
  status: 'open' | 'answered' | 'closed';
  raisedAt: string;
  answer: string | null;
  newValue: string | null;
  answeredAt: string | null;
  closedAt: string | null;
}

export const query = (n: number, patch: Partial<Query> = {}): Query => ({
  id: `0193f0a0-0000-7000-8000-00000000010${n}`,
  siteId: SITES[2].siteId,
  researchId: `5f0c1d2${n}-7a11-4c55-9d10-3a2b4c5d6e7f`,
  check: 'spo2_impossible',
  field: 'spo2',
  oldValue: '970',
  question: 'This SpO₂ is not possible. What does the paper record say?',
  status: 'open',
  raisedAt: '2026-10-20T05:00:00Z',
  answer: null,
  newValue: null,
  answeredAt: null,
  closedAt: null,
  ...patch,
});

export class ResearchServer {
  queries: Query[] = [];

  constructor(readonly api: FakeApi) {
    const ok = (body: unknown) => ({ status: 200, body });
    const total = (check: string, site: string | null) => {
      const cells = CHECKS.find((c) => c[0] === check)![3];
      const found = site
        ? cells[SITES.findIndex((s) => s.siteId === site)]
        : cells.reduce<number>((a, b) => a + b, 0);
      const closed = this.queries.filter(
        (q) => q.status === 'closed' && q.check === check && (!site || q.siteId === site),
      );
      return found - closed.length;
    };
    api.answers.set('GET /research/quality', () =>
      ok({
        refreshedAt: '2026-10-24T20:30:00Z',
        sites: SITES,
        checks: CHECKS.map(([code, kind, field]) => ({ code, kind, field })),
        totals: SITES.map((s) => ({
          siteId: s.siteId,
          weekStart: '2026-10-19',
          visits: 948,
          triaged: 911,
        })),
        counts: CHECKS.flatMap(([check]) =>
          SITES.map((s) => ({
            check,
            siteId: s.siteId,
            weekStart: '2026-10-19',
            count: total(check, s.siteId),
          })),
        ).filter((c) => c.count),
      }),
    );
    api.answers.set('GET /research/quality/findings', (req) => {
      const at = new URL(req.url()).searchParams;
      const [check, site] = [at.get('check')!, at.get('siteId')];
      const n = total(check, site);
      return ok({
        total: n,
        page: 1,
        findings: Array.from({ length: Math.min(n, 100) }, (_, i) => ({
          researchId: `${(0xa31f07c2 + i * 7919).toString(16)}-7a11-4c55-9d10-3a2b4c5d6e7f`,
          siteId: site ?? SITES[i % 7].siteId,
          day: '2026-10-24',
          arrivedAt:
            check === 'arrival_time_missing'
              ? null
              : new Date(Date.UTC(2026, 9, 24, 14, 5) - i * 7_260_000).toISOString(),
          value: VALUE[check] ?? null,
        })),
      });
    });
    api.answers.set('GET /research/queries', () => ok({ queries: this.queries }));
    api.answers.set('POST /research/queries', (req) => {
      const body = req.postDataJSON() as { researchId: string; check: string; question: string };
      const id = `0193f0a0-0000-7000-8000-0000000002${10 + this.queries.length}`;
      const field = CHECKS.find((c) => c[0] === body.check)![2];
      this.queries.push(query(0, { id, field, oldValue: VALUE[body.check] ?? null, ...body }));
      this.route(id);
      return { status: 201, body: { id } };
    });
    api.answers.set('GET /research/site-queries', () =>
      ok({
        queries: this.queries
          .filter((q) => q.status !== 'closed')
          .map((q, i) => ({
            query: q,
            ...(q.field === 'paper_form' || q.check === 'arrival_time_missing'
              ? { token: null, formNo: 'B-117', day: '2026-08-03', arrivedAt: null }
              : {
                  token: `0${62 + i}`,
                  formNo: null,
                  day: '2026-10-18',
                  arrivedAt: '2026-10-18T04:35:00Z',
                }),
            triagedAt: q.check === 'late_entry' ? '2026-10-18T04:50:00Z' : null,
          })),
      }),
    );
    const copy = {
      refreshedAt: '2026-10-25T04:30:00Z',
      reason: 'manual',
      rows: 6638,
      refreshing: false,
      sites: [],
    };
    api.answers.set('POST /research/copy/refresh', () => ok(copy));
  }

  seed(...queries: Query[]) {
    this.queries = queries;
    for (const q of queries) this.route(q.id);
    return this;
  }

  /** The three steps of one query, as the API takes them. */
  route(id: string) {
    const change =
      (status: Query['status'], patch: (req: { postDataJSON(): unknown }) => Partial<Query>) =>
      (req: { postDataJSON(): unknown }) => {
        this.queries = this.queries.map((q) => (q.id === id ? { ...q, status, ...patch(req) } : q));
        return { status: 204 };
      };
    this.api.answers.set(
      `POST /research/queries/${id}/close`,
      change('closed', () => ({ closedAt: '2026-10-25T04:40:00Z' })),
    );
    this.api.answers.set(
      `POST /research/queries/${id}/return`,
      change('open', (r) => ({ ...(r.postDataJSON() as object), answer: null, newValue: null })),
    );
    this.api.answers.set(
      `POST /research/site-queries/${id}/answer`,
      change('answered', (r) => {
        const { answer, value } = r.postDataJSON() as { answer: string; value: string | null };
        return { answer, newValue: value };
      }),
    );
  }
}

/** Signs in and opens the role's research screen from the rail. */
export async function openResearch(page: Page, role: 'Analyst' | 'DEO', ...queries: Query[]) {
  const api = new FakeApi({
    ...sessionFor(role, `Test ${role}`),
    deviceKind: role === 'DEO' ? 'desk' : 'laptop',
  });
  const server = new ResearchServer(api).seed(...queries);
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  const [link, title] =
    role === 'DEO' ? ['Data queries', 'Data queries'] : ['Data checks', 'Data checks'];
  await page.getByRole('link', { name: link }).click();
  await page.getByRole('heading', { level: 1, name: title }).waitFor();
  return server;
}
