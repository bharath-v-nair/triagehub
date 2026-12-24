import { type HttpClient, HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { isUnknownDevice } from '../../core/session/session.service';
import {
  CHANGES_PAGE,
  type DisplayBoard,
  type DisplayChange,
  type DisplayFeedState,
  type DisplaySnapshot,
  applyChanges,
  fromSnapshot,
} from './display';

const stateOf = (e: unknown): DisplayFeedState => {
  if (isUnknownDevice(e)) return 'unpaired';
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0 ? 'offline' : status === 401 || status === 403 ? 'denied' : 'error';
};

/**
 * The display's tokens: `GET /display`, then hub "displayChanged" pushes, caught up from `GET /display/changes` by
 * version after a reconnect or while polling; 410 reloads (LLD §4.7, review S4). Display endpoints only: the device has
 * no staff session. Nothing is cached on the device, so a restart never shows an old list as current.
 */
export class DisplayFeed {
  readonly board = signal<DisplayBoard>({ version: null, tokens: new Map() });
  readonly state = signal<DisplayFeedState>('loading');
  /** When the list was last known to be current (a good load or catch-up). */
  readonly lastGoodAt = signal<number | null>(null);
  #loading: Promise<void> | null = null;
  #catching: Promise<void> | null = null;
  /** Reads in flight. While any runs, pushes are held: applied first, they would move the version past rows the read
   * has not returned yet, and those rows would then be skipped for good. */
  #busy = 0;
  #held: DisplayChange[] = [];

  constructor(
    private readonly http: HttpClient,
    private readonly clock: () => number = Date.now,
  ) {}

  /** A hub push; held while a read runs, then applied if newer than what the read returned. */
  push(change: unknown): void {
    if (typeof (change as DisplayChange | null)?.token !== 'string') return;
    if (this.#busy) this.#held.push(change as DisplayChange);
    else this.#apply([change as DisplayChange]);
  }

  /**
   * Only onto a list that was read. On an empty one (the first read failed, or this display was removed) a push would set a
   * version, and the next catch-up would then skip everyone who was already waiting. The next read is the whole list.
   */
  #apply(changes: DisplayChange[]): void {
    this.board.update((b) => (b.version === null ? b : applyChanges(b, changes)));
  }

  /** One load at a time; a second call while one runs shares it. */
  load(): Promise<void> {
    this.#loading ??= this.#holding(() => this.#load()).finally(() => (this.#loading = null));
    return this.#loading;
  }

  /** One catch-up at a time; a second call while one runs shares it, and so does a load in flight. */
  catchUp(): Promise<void> {
    if (this.#loading) return this.#loading;
    this.#catching ??= this.#holding(() => this.#catchUp()).finally(() => (this.#catching = null));
    return this.#catching;
  }

  /** Runs a read with pushes held; the counter goes up before the request, so a push in the same tick is held too. */
  async #holding(read: () => Promise<void>): Promise<void> {
    this.#busy++;
    try {
      await read();
    } finally {
      if (--this.#busy === 0) {
        const held = this.#held;
        this.#held = [];
        this.#apply(held);
      }
    }
  }

  async #load(): Promise<void> {
    try {
      const s = await firstValueFrom(this.http.get<DisplaySnapshot>(`${API_BASE}/display`));
      this.board.set(fromSnapshot(s));
      this.#good();
    } catch (e) {
      this.#bad(e);
    }
  }

  async #catchUp(): Promise<void> {
    if (this.board().version === null) return this.#load();
    try {
      for (;;) {
        const since = this.board().version;
        const res = await firstValueFrom(
          this.http.get<{ feedVersion?: number; changes?: DisplayChange[] }>(
            `${API_BASE}/display/changes`,
            { params: { since: since ?? 0 } },
          ),
        );
        const changes = res.changes ?? [];
        this.board.update((b) => {
          const next = applyChanges(b, changes);
          const v = res.feedVersion;
          return v !== undefined && (next.version === null || v > next.version)
            ? { ...next, version: v }
            : next;
        });
        if (changes.length < CHANGES_PAGE) break;
      }
      this.#good();
    } catch (e) {
      // 410: too far behind; the reload is the whole truth again.
      if (e instanceof HttpErrorResponse && e.status === 410) await this.#load();
      else this.#bad(e);
    }
  }

  /** A removed TV forgets its tokens: it may be paired again for another hospital. */
  #bad(e: unknown): void {
    const state = stateOf(e);
    if (state === 'unpaired') {
      this.board.set({ version: null, tokens: new Map() });
      this.lastGoodAt.set(null);
    }
    this.state.set(state);
  }

  #good(): void {
    this.state.set('ok');
    this.lastGoodAt.set(this.clock());
  }
}
