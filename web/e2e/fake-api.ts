import { randomUUID } from 'node:crypto';
import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { Page, Request, Route, WebSocketRoute } from '@playwright/test';
import { NOW } from './clock';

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
  /** Holds a central role; the role Admin also exists for one site. */
  central?: boolean;
  /** The site's default temperature unit (ADR 0019 §9). */
  temperatureUnit: 'F' | 'C';
}

/** The real rule set in effect (v2 since step R1), as GET /rules/active serves it. */
export function activeRules(): Record<string, unknown> {
  const def = JSON.parse(readFileSync(resolve(__dirname, '../../rules/v2/rule-set.json'), 'utf8'));
  return { ...def, ruleVersionId: randomUUID(), status: 'published' };
}

export function sessionFor(role: string, displayName = `Test ${role}`): FakeSession {
  return {
    staffId: randomUUID(),
    displayName,
    roles: [role],
    siteId: randomUUID(),
    // A doctor's board runs on a workstation (compact density); nurses triage on tablets.
    deviceKind: role === 'DEO' ? 'desk' : role === 'Doctor' ? 'workstation' : 'tablet',
    idleHideSeconds: 300,
    // 12 h past the later of the real clock and the board tests' fixed noon (e2e/clock.ts): never expired on either.
    shiftExpiresAt: new Date(Math.max(Date.now(), NOW) + 12 * 3600_000).toISOString(),
    temperatureUnit: 'F',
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
  /** The code an admin made for this browser, which the server does not know yet; null = a registered device. */
  deviceCode: string | null = null;
  readonly received: Received[] = [];
  /** Overrides by "METHOD /path" (path after /api/v1, without the query). */
  readonly answers = new Map<string, (req: Request) => { status: number; body?: unknown }>();
  searchResults: unknown[] = [];
  directoryAvailable = true;
  nextToken = 56;
  ruleVersion: Record<string, unknown> = activeRules();
  retriage: unknown[] = [];
  board: Record<string, unknown>[] = [];
  /** GET /staff/doctors-on-shift ("With" names). */
  doctors: { staffId: string; displayName: string }[] = [];
  /** GET /arrivals/{id} by arrival id. */
  readonly details = new Map<string, Record<string, unknown>>();
  readonly previousVisits = new Map<string, unknown[]>();
  feedVersion = 1;
  /** GET /display (S6). */
  display: Record<string, unknown> = { feedVersion: 1, queues: [], withDoctor: [] };
  /** Rows GET /display/changes returns after `since`. */
  displayChanges: { version: number }[] = [];
  /** GET /wall-board items (staff wall board, ADR 0019 §10); null = this browser is not a paired wall board (401). */
  wallBoard: Record<string, unknown>[] | null = null;
  /** The admin has typed the TV's pairing code: the next poll collects the credential. */
  pairingBound = false;
  /** Runs after a command is answered, e.g. to change the board and push a change through the hub. */
  afterCommand: ((path: string, body: unknown) => void) | null = null;
  hub: FakeHub | null = null;

  /** Token issued per arrival id, for the slip page. */
  readonly #tokens = new Map<string, string>();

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
    const slip = /^\/arrivals\/([^/]+)\/slip$/.exec(path);
    if (!custom && req.method() === 'GET' && slip) {
      // The server's slip is an 80 mm HTML page; the fake prints only the token it issued.
      const token = this.#tokens.get(decodeURIComponent(slip[1]));
      return token
        ? route.fulfill({
            status: 200,
            contentType: 'text/html',
            body: `<!doctype html><title>Token ${token}</title><body style="width:80mm;margin:0"><p data-slip-token>${token}</p></body>`,
          })
        : route.fulfill({ status: 404, contentType: 'application/problem+json', body: '{}' });
    }
    const answer = custom ? custom(req) : this.#default(req.method(), path, body ?? {}, url);
    if (answer.status === 0) return route.abort('connectionrefused');
    await route.fulfill({
      status: answer.status,
      contentType: answer.status >= 400 ? 'application/problem+json' : 'application/json',
      body: answer.body === undefined ? '' : JSON.stringify(answer.body),
    });
    if (req.method() === 'POST' && answer.status < 300) this.afterCommand?.(path, body);
  }

  #default(method: string, path: string, body: Body, url: URL): { status: number; body?: unknown } {
    const problem = (status: number, code: string) => ({
      status,
      body: { status, code, title: code },
    });
    if (method === 'GET' && path === '/session')
      return this.signedIn
        ? { status: 200, body: this.signedIn }
        : problem(401, this.deviceCode ? 'device_required' : 'no_session');
    if (method === 'POST' && path === '/devices/enrol') {
      if (body.code !== this.deviceCode) return problem(400, 'code_invalid');
      this.deviceCode = null;
      return { status: 201, body: { deviceId: 'd', siteId: 's', kind: 'desk', label: 'Desk 1' } };
    }
    if (method === 'POST' && path === '/session') {
      if (body.password !== TEST_PASSWORD || body.userName !== 'test.user')
        return problem(401, 'sign_in_failed');
      this.signedIn = this.account;
      return { status: 201, body: this.account };
    }
    if (method === 'POST' && path === '/session/resume' && this.deviceCode)
      return problem(401, 'device_revoked');
    if (method === 'POST' && path === '/session/resume')
      return body.pin === TEST_PIN
        ? { status: 200, body: this.account }
        : problem(401, 'wrong_pin');
    if (method === 'POST' && path === '/session/lock') return { status: 204 };
    // The step-up before a death (ADR 0027 §2): the signed-in person's own PIN again.
    if (method === 'POST' && path === '/session/confirm-pin')
      return body.pin === TEST_PIN ? { status: 204 } : problem(403, 'pin_rejected');
    if (method === 'POST' && path === '/patients/search')
      return {
        status: 200,
        body: { items: this.searchResults, directoryAvailable: this.directoryAvailable },
      };
    if (method === 'POST' && path === '/arrivals') {
      const token = String(this.nextToken++).padStart(3, '0');
      if (body.arrivalId) this.#tokens.set(body.arrivalId, token);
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
    if (method === 'GET' && path === '/rules/active')
      return { status: 200, body: this.ruleVersion };
    if (method === 'GET' && path === '/board/retriage')
      return { status: 200, body: { items: this.retriage } };
    if (method === 'POST' && path === '/hubs/live/negotiate' && this.hub)
      return { status: 200, body: FakeHub.negotiate() };
    if (method === 'GET' && path === '/board')
      return { status: 200, body: { feedVersion: this.feedVersion, items: this.board } };
    if (method === 'GET' && path === '/staff/doctors-on-shift')
      return { status: 200, body: { items: this.doctors } };
    if (method === 'GET' && path === '/display')
      return this.deviceCode
        ? problem(401, 'device_required')
        : { status: 200, body: this.display };
    if (method === 'GET' && path === '/wall-board')
      return this.wallBoard
        ? { status: 200, body: { feedVersion: this.feedVersion, items: this.wallBoard } }
        : problem(401, 'device_required');
    if (method === 'POST' && path === '/display/pairing')
      return {
        status: 201,
        body: { pairingId: 'pairing-1', code: '482913', pollSecret: 'secret', expiresAt: '' },
      };
    if (method === 'GET' && path === '/display/pairing/pairing-1') {
      if (!this.pairingBound) return { status: 202, body: { status: 'waiting' } };
      const kind = this.sent('POST', '/display/pairing').at(-1)?.body.kind;
      if (kind === 'wall_board') this.wallBoard ??= [];
      else {
        this.deviceCode = null;
        this.signedIn = this.account;
      }
      return { status: 200, body: { deviceId: 'd', siteId: 's', kind, label: 'TV' } };
    }
    if (method === 'GET' && path === '/display/changes') {
      const since = Number(url.searchParams.get('since'));
      const changes = this.displayChanges.filter((c) => c.version > since);
      const feedVersion = Math.max(since, ...changes.map((c) => c.version));
      return { status: 200, body: { feedVersion, changes } };
    }
    if (method === 'GET' && path === '/changes')
      return { status: 200, body: { feedVersion: this.feedVersion, changes: [] } };
    const arrival = /^\/arrivals\/([^/]+)(\/[a-z-]+)?(\/[^/]+\/amendments)?$/.exec(path);
    if (arrival && method === 'GET' && !arrival[2]) {
      const d = this.details.get(arrival[1]);
      return d ? { status: 200, body: d } : problem(404, 'not_found');
    }
    if (arrival && method === 'GET' && arrival[2] === '/previous-visits')
      return {
        status: 200,
        body: { items: this.previousVisits.get(arrival[1]) ?? [], ehealthLink: null },
      };
    if (arrival && method === 'POST' && arrival[2] === '/seen') return { status: 204 };
    if (
      arrival &&
      method === 'POST' &&
      [
        '/assessments',
        '/treatments',
        '/mlc',
        '/disposition',
        '/left-ed',
        '/calls',
        '/lwbs',
      ].includes(arrival[2] ?? '')
    )
      return { status: 201, body: { ...(body as object), id: randomUUID() } };
    const triage = /^\/arrivals\/([^/]+)\/triages$/.exec(path);
    if (method === 'POST' && triage) {
      const b = body as Body & { confirmedZone?: string; suggestedZone?: string };
      return {
        status: 201,
        body: {
          triageId: randomUUID(),
          arrivalId: triage[1],
          seq: 1,
          confirmedZone: b.confirmedZone,
          suggestedZone: b.suggestedZone,
          serverZone: b.suggestedZone,
          mismatch: false,
          moreUrgent: false,
          validationFlags: [],
        },
      };
    }
    return problem(404, 'not_found');
  }
}

const RS = '\x1e';

/**
 * The SignalR hub (JSON protocol over a WebSocket) as the browser sees it: negotiate, handshake, then invocations the
 * test pushes to every connected page, as the server's dispatcher does after a commit (ADR 0010).
 */
export class FakeHub {
  readonly #sockets = new Set<WebSocketRoute>();

  static negotiate() {
    return {
      negotiateVersion: 1,
      connectionId: randomUUID(),
      connectionToken: randomUUID(),
      availableTransports: [{ transport: 'WebSockets', transferFormats: ['Text', 'Binary'] }],
    };
  }

  async attach(page: Page, api: FakeApi): Promise<void> {
    api.hub = this;
    await page.routeWebSocket(/\/api\/v1\/hubs\/live/, (ws) => {
      ws.onMessage((m) => {
        for (const frame of String(m).split(RS).filter(Boolean)) {
          const msg = JSON.parse(frame) as { protocol?: string; type?: number };
          if (msg.protocol) {
            ws.send(`{}${RS}`);
            this.#sockets.add(ws);
          }
        }
      });
      ws.onClose(() => this.#sockets.delete(ws));
    });
  }

  /** The server going away: every socket closes (the client then reconnects through negotiate). */
  drop(): void {
    this.#sockets.forEach((ws) => void ws.close());
    this.#sockets.clear();
  }

  /** The server ending the connection on purpose (a Close message, as LiveHub's Abort does): the client doesn't retry. */
  close(): void {
    this.#sockets.forEach((ws) => {
      ws.send(JSON.stringify({ type: 7 }) + RS);
      void ws.close();
    });
    this.#sockets.clear();
  }

  get connected(): number {
    return this.#sockets.size;
  }

  push(target: 'change' | 'displayChanged' | 'wallChanged', payload: unknown): void {
    const frame = JSON.stringify({ type: 1, target, arguments: [payload] }) + RS;
    this.#sockets.forEach((ws) => ws.send(frame));
  }
}

export async function fakeApiFor(page: Page, role: string, displayName?: string) {
  const api = new FakeApi(sessionFor(role, displayName));
  await api.attach(page);
  return api;
}

/** Shift sign-in through S1: username and password, Continue, then the PIN (typed, as on a desk keyboard). */
export async function signIn(
  page: Page,
  pin = TEST_PIN,
  password = TEST_PASSWORD,
  path = '/signin',
): Promise<void> {
  await page.goto(path);
  await page.getByLabel('Username').fill('test.user');
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Continue' }).click();
  await page.getByLabel('PIN for this device', { exact: true }).fill(pin);
  if (pin.length === 4) await page.getByRole('button', { name: 'Sign in' }).click();
}

/** Console lines the app printed, to check that no patient identifier was logged. */
export function collectConsole(page: Page): string[] {
  const lines: string[] = [];
  page.on('console', (m) => lines.push(m.text()));
  return lines;
}

/** The device outbox (IndexedDB), by kind and status: what the screens queued, whether or not it was sent yet. */
export function outbox(page: Page): Promise<{ kind: string; status: string }[]> {
  return page.evaluate(
    () =>
      new Promise<{ kind: string; status: string }[]>((done, fail) => {
        const open = indexedDB.open('triagehub-live');
        open.onerror = () => fail(open.error);
        open.onsuccess = () => {
          const req = open.result.transaction('outbox').objectStore('outbox').getAll();
          req.onsuccess = () => {
            done(
              req.result.map((e: { kind: string; status: string }) => ({
                kind: e.kind,
                status: e.status,
              })),
            );
            open.result.close();
          };
          req.onerror = () => fail(req.error);
        };
      }),
  );
}
