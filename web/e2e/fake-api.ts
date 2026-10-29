import { randomUUID } from 'node:crypto';
import type { Page, Request, Route } from '@playwright/test';

/** Test-only sign-in values; nothing real. */
export const TEST_PASSWORD = 'test-only-password';
export const TEST_PIN = '4821';

export interface FakeSession {
  staffId: string;
  displayName: string;
  roles: string[];
  siteId: string;
  deviceKind: string;
  idleHideSeconds: number;
  shiftExpiresAt: string;
}

export function sessionFor(role: string, displayName = `Test ${role}`): FakeSession {
  return {
    staffId: randomUUID(),
    displayName,
    roles: [role],
    siteId: randomUUID(),
    deviceKind: role === 'DEO' ? 'desk' : 'tablet',
    idleHideSeconds: 300,
    shiftExpiresAt: new Date(Date.now() + 12 * 3600_000).toISOString(),
  };
}

interface Body {
  userName?: string;
  password?: string;
  pin?: string;
  arrivalId?: string;
  patientId?: string;
}

export interface Received {
  method: string;
  path: string;
  headers: Record<string, string>;
  body: unknown;
}

/**
 * The API as the screens see it, per test (each test owns its fake and its data). Unknown calls answer 404 and are
 * recorded, so a test can check exactly what the screen sent.
 */
export class FakeApi {
  signedIn: FakeSession | null = null;
  readonly received: Received[] = [];
  /** Overrides by "METHOD /path" (path after /api/v1, without the query). */
  readonly answers = new Map<string, (req: Request) => { status: number; body?: unknown }>();
  searchResults: unknown[] = [];
  directoryAvailable = true;
  nextToken = 56;

  constructor(readonly account: FakeSession) {}

  async attach(page: Page): Promise<void> {
    await page.route('**/api/v1/**', (route) => this.#handle(route));
  }

  sent(method: string, path: string): Received[] {
    return this.received.filter((r) => r.method === method && r.path === path);
  }

  async #handle(route: Route): Promise<void> {
    const req = route.request();
    const url = new URL(req.url());
    const path = url.pathname.replace(/^\/api\/v1/, '');
    const body = (req.postData() ? req.postDataJSON() : undefined) as Body | undefined;
    this.received.push({ method: req.method(), path, headers: req.headers(), body });
    const custom = this.answers.get(`${req.method()} ${path}`);
    const answer = custom ? custom(req) : this.#default(req.method(), path, body ?? {});
    if (answer.status === 0) return route.abort('connectionrefused');
    await route.fulfill({
      status: answer.status,
      contentType: answer.status >= 400 ? 'application/problem+json' : 'application/json',
      body: answer.body === undefined ? '' : JSON.stringify(answer.body),
    });
  }

  #default(method: string, path: string, body: Body): { status: number; body?: unknown } {
    const problem = (status: number, code: string) => ({
      status,
      body: { status, code, title: code },
    });
    if (method === 'GET' && path === '/session')
      return this.signedIn ? { status: 200, body: this.signedIn } : problem(401, 'no_session');
    if (method === 'POST' && path === '/session') {
      if (body.password !== TEST_PASSWORD || body.userName !== 'test.user')
        return problem(401, 'sign_in_failed');
      this.signedIn = this.account;
      return { status: 201, body: this.account };
    }
    if (method === 'POST' && path === '/session/resume')
      return body.pin === TEST_PIN
        ? { status: 200, body: this.account }
        : problem(401, 'wrong_pin');
    if (method === 'POST' && path === '/session/lock') return { status: 204 };
    if (method === 'GET' && path === '/patients/search')
      return {
        status: 200,
        body: { items: this.searchResults, directoryAvailable: this.directoryAvailable },
      };
    if (method === 'POST' && path === '/arrivals') {
      const token = String(this.nextToken++).padStart(3, '0');
      return {
        status: 201,
        body: {
          arrivalId: body.arrivalId,
          patientId: body.patientId,
          token,
          arrivedAt: new Date().toISOString(),
          status: 'waiting',
          currentZone: null,
          nextRetriageDueAt: null,
          version: 1,
        },
      };
    }
    return problem(404, 'not_found');
  }
}

export async function fakeApiFor(page: Page, role: string, displayName?: string) {
  const api = new FakeApi(sessionFor(role, displayName));
  await api.attach(page);
  return api;
}

/** Shift sign-in through S1. */
export async function signIn(page: Page, pin = TEST_PIN): Promise<void> {
  await page.goto('/signin');
  await page.getByLabel('Username').fill('test.user');
  await page.getByLabel('Password', { exact: true }).fill(TEST_PASSWORD);
  await page.getByLabel('PIN for this device').fill(pin);
  await page.getByRole('button', { name: 'Sign in' }).click();
}

/** Console lines the app printed, to check that no patient identifier was logged. */
export function collectConsole(page: Page): string[] {
  const lines: string[] = [];
  page.on('console', (m) => lines.push(m.text()));
  return lines;
}
