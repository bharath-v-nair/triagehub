import { type HttpClient, HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { isUnknownDevice } from '../../core/session/session.service';
import type { WallBoardItem } from './wall-board';

/**
 * `unpaired`: this browser has no device credential, or a revoked one, so it may pair. `forbidden`: a device that is not a
 * wall board (a workstation, signed in or not, the waiting-room display): never paired from here, or it would lose its own
 * credential.
 */
export type WallFeedState = 'loading' | 'ok' | 'offline' | 'error' | 'unpaired' | 'forbidden';

const stateOf = (e: unknown): WallFeedState => {
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0
    ? 'offline'
    : isUnknownDevice(e)
      ? 'unpaired'
      : status === 401 || status === 403
        ? 'forbidden'
        : 'error';
};

/**
 * The wall board's data: `GET /wall-board`, read again after each hub "wallChanged" nudge (version only), after a reconnect
 * and on a timer (ADR 0019 §10). No catch-up by version: every read is the whole board, so a missed nudge costs at most one
 * timer period. Nothing is cached on the TV, so a restart never shows an old board as current.
 */
export class WallBoardFeed {
  readonly items = signal<WallBoardItem[]>([]);
  readonly state = signal<WallFeedState>('loading');
  /** When the board was last known to be current (a good read). */
  readonly lastGoodAt = signal<number | null>(null);
  /** The newest feed version this TV has read or been told about. */
  #version = -1;
  #reading: Promise<void> | null = null;
  /** A nudge or reload arrived during a read: read once more after it, so the newest change is never skipped. */
  #again = false;

  constructor(
    private readonly http: HttpClient,
    private readonly clock: () => number = Date.now,
  ) {}

  /** One read at a time; a call during a read asks for exactly one more read after it. */
  load(): Promise<void> {
    if (this.#reading) {
      this.#again = true;
      return this.#reading;
    }
    this.#reading = this.#read().finally(() => {
      this.#reading = null;
      if (this.#again) {
        this.#again = false;
        void this.load();
      }
    });
    return this.#reading;
  }

  /** A hub nudge: reads again only when it is newer than what this TV has. */
  nudge(payload: unknown): void {
    const v = (payload as { version?: unknown } | null)?.version;
    if (typeof v === 'number' && v <= this.#version) return;
    void this.load();
  }

  async #read(): Promise<void> {
    try {
      const res = await firstValueFrom(
        this.http.get<{ feedVersion?: number; items?: WallBoardItem[] }>(`${API_BASE}/wall-board`),
      );
      this.items.set(res.items ?? []);
      this.#version = Math.max(this.#version, res.feedVersion ?? -1);
      this.state.set('ok');
      this.lastGoodAt.set(this.clock());
    } catch (e) {
      this.state.set(stateOf(e));
    }
  }
}
