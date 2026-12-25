import { DOCUMENT } from '@angular/common';
import { HttpClient, HttpErrorResponse, type HttpInterceptorFn } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { Router } from '@angular/router';
import { catchError, firstValueFrom, throwError, timeout } from 'rxjs';
import { API_BASE, type Session } from '../api/api';
import { SessionService } from '../session/session.service';
import { LiveDb } from '../store/live-db';
import { SyncWorker } from '../sync/sync-worker';
import { demoOn } from './demo-mode';
import type { DemoScreen } from './demo-screens';

/** A tap waits this long in all for the free server to wake, asking again every few seconds. */
const WAKE_MS = 180_000;
const RETRY_MS = 3_000;
const ANSWER_MS = 30_000;
/** Longer than this without an answer, the page says that the server is waking. */
export const SLOW_MS = 2_500;

/** The server ends a session after 15 minutes without a sign of a person; most calls of the app do not count as one. */
const SIGN_OF_LIFE_MS = 5 * 60_000;
const TAPPED = 'triagehub-demo-tapped';

/** True once, for the page that a tap has just opened: the server named this session a moment ago. */
export function justTapped(now = Date.now()): boolean {
  const at = Number(sessionStorage.getItem(TAPPED));
  sessionStorage.removeItem(TAPPED);
  return now - at < 60_000;
}

/** The server says this browser's session or device is over (SessionMiddleware); a wrong PIN is not one of them. */
const ENDED = [
  'session_idle',
  'session_expired',
  'session_required',
  'device_required',
  'device_revoked',
];

/** No answer, or the host's proxy answering for a server that is still starting. */
const asleep = (e: unknown) =>
  !(e instanceof HttpErrorResponse) || [0, 502, 503, 504].includes(e.status);
const pause = (ms: number) => new Promise<void>((done) => setTimeout(done, ms));

/**
 * The hosted demo (ADR 0052): one tap on a role opens its screen, and nothing on that path asks for a PIN or a password.
 * Off everywhere else: without the mark in index.html there is no start screen, no bar, and the lock works as it always does.
 */
@Injectable({ providedIn: 'root' })
export class DemoService {
  readonly #document = inject(DOCUMENT);
  readonly #http = inject(HttpClient);
  readonly #router = inject(Router);
  readonly #session = inject(SessionService);
  readonly #db = inject(LiveDb);
  readonly #sync = inject(SyncWorker);
  readonly on = demoOn();
  /** The screen a tap is opening. */
  readonly opening = signal<string | null>(null);
  readonly waking = signal(false);
  readonly problem = signal('');
  /** The last visit ran out: the start screen says so. */
  readonly ended = signal(false);

  #lastSign = Date.now();
  #leaving = false;

  constructor() {
    if (!this.on) return;
    const window = this.#document.defaultView!;
    // Listeners run in the order they were added, so this one comes before any screen's.
    window.addEventListener('beforeunload', (e) => {
      if (this.#leaving) e.stopImmediatePropagation();
    });
    // Back or Forward may show the page as a tap left it, with its buttons still busy.
    window.addEventListener('pageshow', (e) => {
      if (e.persisted) this.go(window.location.pathname);
    });
    for (const input of ['pointerdown', 'keydown'])
      window.addEventListener(input, () => this.#signOfLife(), { passive: true });
    // Another tab may have switched the role: tabs share one sign-in.
    this.#document.addEventListener('visibilitychange', () => {
      if (
        this.#document.visibilityState === 'visible' &&
        this.#session.session() &&
        !this.opening()
      )
        void this.#session.refresh();
    });
  }

  #signOfLife(): void {
    if (!this.#session.staffId() || this.opening() || Date.now() - this.#lastSign < SIGN_OF_LIFE_MS)
      return;
    this.#lastSign = Date.now();
    this.#send('GET', '/session', undefined, { 'X-User-Activity': '1' }).catch(() => undefined);
  }

  /** A tap always wins: the browser becomes that device, the role is signed in, and all that the last one left is cleared. */
  async open(screen: DemoScreen): Promise<void> {
    if (this.opening()) return;
    this.opening.set(screen.id);
    this.problem.set('');
    const slow = setTimeout(() => this.waking.set(true), SLOW_MS);
    try {
      // What the last role saved goes out first, while its session is still the one in the cookie.
      if (this.#session.staffId()) await Promise.race([this.#sync.drain(), pause(1_500)]);
      const session = await this.#signIn(screen, Date.now() + WAKE_MS);
      await this.#forget();
      await this.#session.leaveFor(session);
      sessionStorage.setItem(TAPPED, String(Date.now()));
      this.go(screen.home);
    } catch (e) {
      const status = e instanceof HttpErrorResponse ? e.status : 0;
      this.problem.set(
        status === 429
          ? 'Too many taps. Wait a minute, then tap again.'
          : 'The demo did not answer. Tap again.',
      );
      this.opening.set(null);
    } finally {
      clearTimeout(slow);
      this.waking.set(false);
    }
  }

  /** A full page load, so no screen, timer or live connection of the last role is left. No screen may ask to stay. */
  go(path: string): void {
    this.#leaving = true;
    this.#document.location.assign(path);
  }

  /** Asks until the server answers. */
  async awake(until = Date.now() + WAKE_MS): Promise<void> {
    await this.#retry(() => this.#send('GET', '/try/info'), until);
  }

  /** An ended session: back to the start screen. During a tap the old session ends on purpose. */
  end(): void {
    if (this.opening() || !this.#session.session()) return;
    this.ended.set(true);
    void this.#session.forget();
    // Before the first screen the router picks the start screen by itself.
    if (this.#router.navigated) void this.#router.navigateByUrl('/start');
  }

  async #signIn(screen: DemoScreen, until: number): Promise<Session> {
    // The first answer also gives the browser the anti-forgery cookie that the two writes need.
    if ((await this.#retry(() => this.#kind(), until)) !== screen.device)
      await this.#retry(() => this.#send('POST', '/try/device', { kind: screen.device }), until);
    return screen.role
      ? this.#retry(() => this.#send<Session>('POST', '/try/session', { role: screen.role }), until)
      : this.#retry(() => this.#send<Session>('GET', '/session'), until);
  }

  /** The kind of device this browser is now, null when it is none. */
  async #kind(): Promise<string | null> {
    try {
      return (await this.#send<Session>('GET', '/session')).deviceKind ?? null;
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 401)
        return (e.error as { deviceKind?: string } | null)?.deviceKind ?? null;
      throw e;
    }
  }

  #send<T>(
    method: 'GET' | 'POST',
    path: string,
    body?: unknown,
    headers: Record<string, string> = {},
  ): Promise<T> {
    return firstValueFrom(
      this.#http
        .request<T>(method, `${API_BASE}${path}`, { body, headers })
        .pipe(timeout(ANSWER_MS)),
    );
  }

  async #retry<T>(ask: () => Promise<T>, until: number): Promise<T> {
    for (;;) {
      try {
        return await ask();
      } catch (e) {
        if (!asleep(e) || Date.now() + RETRY_MS > until) throw e;
        await pause(RETRY_MS);
      }
    }
  }

  /** Lock, names, PINs, saved work and lists of the last role. */
  async #forget(): Promise<void> {
    await Promise.all(this.#db.tables.map((table) => table.clear()));
  }
}

/** Demo only: the first call that finds the session over leads back to the start screen. */
export const demoSessionInterceptor: HttpInterceptorFn = (req, next) => {
  if (!demoOn()) return next(req);
  const demo = inject(DemoService);
  return next(req).pipe(
    catchError((e: unknown) => {
      if (
        e instanceof HttpErrorResponse &&
        e.status === 401 &&
        ENDED.includes((e.error as { code?: string } | null)?.code ?? '')
      )
        demo.end();
      return throwError(() => e);
    }),
  );
};
