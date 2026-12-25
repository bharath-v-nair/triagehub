import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../api/api';
import { LiveDb } from '../store/live-db';

const CACHE_KEY = 'session';
const ROSTER_KEY = 'roster';

/** The server does not know this browser as a device (never connected, or removed): only a new code helps. */
export const isUnknownDevice = (e: unknown): boolean =>
  e instanceof HttpErrorResponse &&
  e.status === 401 &&
  ['device_required', 'device_revoked'].includes((e.error as { code?: string } | null)?.code ?? '');

/** Someone signed in on this device this shift: who the lock screen offers to resume (ADR 0009). */
export interface RosterEntry {
  session: Session;
  signedInAt: number;
}

/**
 * Who is signed in on this device. Starts from the copy cached at the last online check, so the app opens offline
 * (ADR 0005) and renders at once on a cold start (ADR 0004); `refresh()` then asks the server.
 * No session = the read-only snapshot tour (S22).
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly session = signal<Session | null>(null);
  /** Known once the server answered, even with nobody signed in: a 401 from a registered device names its kind. */
  readonly #signedOutKind = signal<string | null>(null);
  readonly #unknownDevice = signal(false);
  /** The server answered that this browser is not a registered device: only an admin's code helps, not a password. */
  readonly unknownDevice = this.#unknownDevice.asReadonly();
  readonly deviceKind = computed(() => this.session()?.deviceKind ?? this.#signedOutKind());
  readonly staffId = computed(() => this.session()?.staffId ?? null);
  readonly mode = computed(() => (this.staffId() ? 'live' : 'tour'));
  #markChecked: () => void = () => undefined;
  /** Settles after the first server check (answered or not): what kind of device this is is known by then. */
  readonly checked = new Promise<void>((resolve) => (this.#markChecked = resolve));

  async restore(): Promise<void> {
    this.session.set((await this.#db.getMeta<Session>(CACHE_KEY)) ?? null);
  }

  /** A shift sign-in or a resume: this person is now the active user (and the author of new commands). */
  async adopt(session: Session, now = Date.now()): Promise<void> {
    this.session.set(session);
    await this.#db.setMeta(CACHE_KEY, session);
    const others = (await this.roster(now)).filter((r) => r.session.staffId !== session.staffId);
    await this.#db.setMeta(ROSTER_KEY, [...others, { session, signedInAt: now }]);
  }

  /** For the page load that follows at once: it opens as this person. This page does not change any more. */
  async leaveFor(session: Session): Promise<void> {
    await this.#db.setMeta(CACHE_KEY, session);
  }

  /** Staff signed in on this device whose shift has not ended. */
  async roster(now = Date.now()): Promise<RosterEntry[]> {
    const all = (await this.#db.getMeta<RosterEntry[]>(ROSTER_KEY)) ?? [];
    return all.filter(
      (r) => !r.session.shiftExpiresAt || Date.parse(r.session.shiftExpiresAt) > now,
    );
  }

  /** Any refusal can be the first news that an admin removed this device, so sign-in and resume pass theirs here too. */
  noteRefusal(e: unknown): boolean {
    const unknown = isUnknownDevice(e);
    if (unknown) this.#unknownDevice.set(true);
    return unknown;
  }

  /** The code was accepted: the sign-in form may show, even if the check that follows gets no answer. */
  deviceConnected(): void {
    this.#unknownDevice.set(false);
    void this.refresh();
  }

  /** Nobody is signed in here any more. */
  async forget(): Promise<void> {
    this.session.set(null);
    await this.#db.meta.delete(CACHE_KEY);
  }

  /** 401 clears the session; no response keeps the cached one (offline). True when the server answered who is signed in. */
  async refresh(): Promise<boolean> {
    try {
      return await this.#refresh();
    } finally {
      this.#markChecked();
    }
  }

  async #refresh(): Promise<boolean> {
    try {
      const fresh = await firstValueFrom(this.#http.get<Session>(`${API_BASE}/session`));
      this.#unknownDevice.set(false);
      this.session.set(fresh);
      await this.#db.setMeta(CACHE_KEY, fresh);
      // A sign-in this app did not see (the Development sign-in page) still belongs on the lock screen, or a lock
      // would leave nobody to resume with the PIN.
      const roster = await this.roster();
      if (fresh.staffId && !roster.some((r) => r.session.staffId === fresh.staffId))
        await this.#db.setMeta(ROSTER_KEY, [...roster, { session: fresh, signedInAt: Date.now() }]);
      return true;
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 401) {
        const problem = e.error as { deviceKind?: string } | null;
        this.#signedOutKind.set(problem?.deviceKind ?? null);
        if (!this.noteRefusal(e)) this.#unknownDevice.set(false);
        await this.forget();
        return true;
      }
      return false;
    }
  }
}
