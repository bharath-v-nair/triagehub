import { randomUUID } from 'node:crypto';
import type { Page } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';

/** The data assistant's fake answers (ADR 0032), shared by the e2e tests and the review screenshots. */
export const QUESTION = 'How many patients came in each zone in week 12, by shift?';

export const SQL = `select zone, shift,
       count(*) as patients,
       count(*) filter (where mode_of_arrival = 'ambulance') as by_ambulance,
       round(avg(triage_minutes)::numeric, 1) as mean_triage_minutes
  from analytics.visit
 where pilot_week = 12 and not is_duplicate
 group by zone, shift`;

export const draft = (o: Record<string, unknown> = {}) => ({
  draftId: randomUUID(),
  outcome: 'drafted',
  sql: SQL,
  explanation:
    'Counts week 12 patients in each zone and shift, with ambulance arrivals and the mean minutes to triage.',
  message: null,
  ...o,
});

export const ran = (o: Record<string, unknown> = {}) => ({
  outcome: 'ran',
  columns: ['zone', 'shift', 'patients', 'by_ambulance', 'mean_triage_minutes'],
  rows: [
    ['red', 'day', 64, 41, 3.2],
    ['red', 'evening', 58, 37, 3.6],
    ['red', 'night', 39, 28, 4.1],
    ['yellow', 'day', 512, 66, 7.9],
    ['yellow', 'evening', 431, 52, 8.4],
    ['yellow', 'night', 240, 31, 9.8],
    ['green', 'day', 803, '<5', 10.2],
    ['green', 'evening', 466, '<5', 11.0],
    [null, 'night', 12, 0, null],
  ],
  ordered: false,
  more: false,
  hiddenCells: 2,
  hiddenRows: 3,
  message: null,
  ...o,
});

export const report = (week: number) => ({
  outcome: 'ran',
  message: null,
  report: {
    fromWeek: week,
    toWeek: week,
    arrivals: 2843,
    coverage: 0.912,
    nightCoverage: 0.805,
    completeness: 0.94,
    medianTriageMinutes: 8.5,
    duplicateShare: 0.021,
    rangeWarnings: null,
    outages: 1,
  },
});

/** Signs in and opens the screen from the rail, with the happy answers in place. */
export async function openData(
  page: Page,
  role = 'Admin',
  deviceKind = 'laptop',
  status: { available: boolean; message: string | null } = { available: true, message: null },
) {
  const api = new FakeApi({ ...sessionFor(role, `Test ${role}`), deviceKind });
  api.answers.set('GET /ai/data/status', () => ({
    status: 200,
    body: status,
  }));
  api.answers.set('POST /ai/data/ask', () => ({ status: 200, body: draft() }));
  api.answers.set('POST /ai/data/run', () => ({ status: 200, body: ran() }));
  api.answers.set('GET /ai/data/report', (req) => ({
    status: 200,
    body: report(Number(new URL(req.url()).searchParams.get('week'))),
  }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Pilot data' }).click();
  await page.getByRole('heading', { level: 1, name: 'Ask the pilot data' }).waitFor();
  return api;
}

export async function askQuestion(page: Page, question = QUESTION) {
  await page.getByLabel('Your question').fill(question);
  await page.getByRole('button', { name: 'Write the query' }).click();
}
