import type { Page } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { ago, inMin, startClock } from './clock';

/** Staff wall board test data (ADR 0019 §10): the display-safe projection only, never a name, complaint or id. */
export { ago, inMin } from './clock';
let n = 100;
/** One item of the display-safe projection (GET /wall-board): never a name, complaint or id. */
export const wall = (o: Record<string, unknown> = {}) => ({
  token: String(++n),
  zone: 'green',
  arrivedAt: ago(10),
  waitingMinutes: 10,
  timerState: 'on_time',
  nextRetriageDueAt: null,
  stage: 'triaged',
  status: 'waiting',
  withDoctor: null,
  rulesZone: null,
  alert: false,
  ...o,
});

/** A morning in the department: 15 open arrivals, three that need a doctor now. */
export const department = () => [
  wall({
    token: '061',
    zone: null,
    stage: 'registered',
    status: 'awaiting_death_confirmation',
    arrivedAt: ago(2),
  }),
  wall({ token: '058', zone: 'green', rulesZone: 'red', alert: true, arrivedAt: ago(6) }),
  wall({ token: '052', zone: 'red', arrivedAt: ago(14) }),
  wall({
    token: '047',
    zone: 'red',
    stage: 'seen',
    withDoctor: 'Dr Priya V',
    arrivedAt: ago(25),
    timerState: 'overdue',
    nextRetriageDueAt: inMin(-4),
  }),
  wall({ token: '063', zone: null, stage: 'registered', arrivedAt: ago(4) }),
  wall({ token: '064', zone: null, stage: 'registered', arrivedAt: ago(1) }),
  wall({ token: '041', zone: 'yellow', arrivedAt: ago(48) }),
  wall({
    token: '049',
    zone: 'yellow',
    arrivedAt: ago(22),
    timerState: 'due_soon',
    nextRetriageDueAt: inMin(3),
  }),
  wall({ token: '053', zone: 'yellow', arrivedAt: ago(12) }),
  wall({
    token: '044',
    zone: 'yellow',
    stage: 'seen',
    withDoctor: 'Dr Anil K',
    arrivedAt: ago(35),
  }),
  wall({ token: '038', zone: 'green', arrivedAt: ago(130) }),
  wall({ token: '046', zone: 'green', arrivedAt: ago(40) }),
  wall({ token: '050', zone: 'green', arrivedAt: ago(28) }),
  wall({ token: '055', zone: 'green', arrivedAt: ago(9) }),
  wall({
    token: '040',
    zone: 'green',
    stage: 'seen',
    withDoctor: 'Dr Meera S',
    arrivedAt: ago(60),
  }),
];

/** A paired wall board: a device credential, no staff session (GET /session answers 401). */
export function wallApi(items: Record<string, unknown>[] | null = department()): FakeApi {
  const api = new FakeApi(sessionFor('Nurse'));
  api.wallBoard = items;
  api.feedVersion = 40;
  // A paired wall board: the session call names its kind and no staff member (as the server answers a screen).
  if (items !== null)
    api.signedIn = {
      roles: [],
      siteId: 's',
      deviceKind: 'wall_board',
      idleHideSeconds: 0,
      demo: false,
      careAreas: [],
    } as never;
  return api;
}

export async function openWall(page: Page, api: FakeApi, hub = new FakeHub()) {
  await startClock(page);
  await api.attach(page);
  await hub.attach(page, api);
  await page.goto('/wall');
  return hub;
}
