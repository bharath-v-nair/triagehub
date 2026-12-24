import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom, timeout } from 'rxjs';
import { API_BASE, type Session } from '../api/api';

/**
 * What a demo stack tells the app (GET /api/v1/dev/info, mapped only on the local and hosted demo stacks): the demo start
 * page a signed-out visitor lands on, and the PIN the lock screen shows. In production the route does not exist, so the
 * app has neither; the PIN itself is never in the app's code.
 */
export interface DemoInfo {
  pin: string;
  startPage: string;
}

/** Only a 4-digit PIN and a start page on this app's own dev or demo path: an answer can never send the visitor to another site. */
export function readDemoInfo(body: unknown): DemoInfo | null {
  if (typeof body !== 'object' || body === null) return null;
  const { pin, startPage } = body as Record<string, unknown>;
  return typeof pin === 'string' &&
    /^\d{4}$/.test(pin) &&
    typeof startPage === 'string' &&
    /^\/api\/v1\/(dev|try)(\/|$)/.test(startPage)
    ? { pin, startPage }
    : null;
}

/**
 * Where a signed-out visitor goes instead of the sign-in screen on a demo stack: the start page, unless they asked for the
 * real sign-in (`/signin?manual=1`, linked from the start page). The same for a TV that is not paired (`/display`): its code
 * would wait for an admin whom a demo does not have. Anyone signed in, or a paired TV, stays.
 */
export function demoStartFor(
  url: string,
  session: Session | null,
  info: DemoInfo | null,
): string | null {
  if (!info || session) return null;
  const [path, query = ''] = url.split('#')[0].split('?');
  if (!['/', '/signin', '/display'].includes(path)) return null;
  return new URLSearchParams(query).has('manual') ? null : info.startPage;
}

@Injectable({ providedIn: 'root' })
export class DemoInfoService {
  readonly #http = inject(HttpClient);
  readonly info = signal<DemoInfo | null>(null);
  #loaded: Promise<DemoInfo | null> | undefined;

  /** One info route: the dev stack's (`dev`) or the hosted demo's (`try`); a 404 or no answer in 3 s rejects. */
  #ask(route: 'dev' | 'try'): Promise<DemoInfo | null> {
    return firstValueFrom(
      this.#http.get<unknown>(`${API_BASE}/${route}/info`).pipe(timeout(3_000)),
    ).then(readDemoInfo, () => null);
  }

  /** Asks once; no answer (production: 404, offline, or none within 3 s) is no demo info. */
  load(): Promise<DemoInfo | null> {
    this.#loaded ??= Promise.all([this.#ask('dev'), this.#ask('try')])
      .then(([dev, hosted]) => dev ?? hosted)
      .then(
        (info) => {
          this.info.set(info);
          return info;
        },
        () => null,
      );
    return this.#loaded;
  }
}
