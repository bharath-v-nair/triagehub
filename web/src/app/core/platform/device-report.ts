import { HttpClient, type HttpInterceptorFn } from '@angular/common/http';
import { DestroyRef, Injectable, effect, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../api/api';
import { SyncWorker } from '../sync/sync-worker';
import { ensurePersistentStorage, type StorageProtection } from './storage-persistence';

/** A report reaches the server at least this often while the app is open, so "last seen" means "open and reachable". */
export const HEARTBEAT_MS = 60_000;

export interface DeviceState {
  /** Commands saved here and not yet accepted by the server (pending or rejected). */
  unsent: number;
  oldestUnsentAt: number | null;
  storage: StorageProtection;
}

/**
 * What this device tells the server on every call (S7 live ops, N33, ADR 0015 B6). The oldest command goes as an age in
 * seconds, so a wrong device clock cannot hide it; the server turns it into its own time.
 */
export function reportHeaders(state: DeviceState, now: number): Record<string, string> {
  const headers: Record<string, string> = { 'X-Sync-Backlog': String(state.unsent) };
  if (state.unsent > 0 && state.oldestUnsentAt !== null)
    headers['X-Sync-Oldest-Age'] = String(
      Math.max(0, Math.floor((now - state.oldestUnsentAt) / 1000)),
    );
  if (state.storage !== 'unsupported')
    headers['X-Storage-Persisted'] = state.storage === 'protected' ? '1' : '0';
  return headers;
}

/**
 * Holds the device's storage protection and sends a heartbeat: every minute, and as soon as the outbox empties, so the ops
 * view learns the backlog is clear even when the tablet then sits idle (no further calls).
 */
@Injectable({ providedIn: 'root' })
export class DeviceReport {
  readonly storage = signal<StorageProtection>('unsupported');
  readonly #sync = inject(SyncWorker);
  readonly #http = inject(HttpClient);
  #started = false;

  state(): DeviceState {
    return {
      unsent: this.#sync.unsent(),
      oldestUnsentAt: this.#sync.oldestUnsentAt(),
      storage: this.storage(),
    };
  }

  /** Needs an injection context (effect). */
  start(): void {
    if (this.#started) return;
    this.#started = true;
    void ensurePersistentStorage().then((s) => this.storage.set(s));
    const timer = setInterval(() => void this.beat(), HEARTBEAT_MS);
    inject(DestroyRef).onDestroy(() => clearInterval(timer));
    let had = 0;
    effect(() => {
      const unsent = this.#sync.unsent();
      if (had > 0 && unsent === 0) void this.beat();
      had = unsent;
    });
  }

  /** Any answer will do (a 401 after idle still records the report): the device check runs before the session check. */
  async beat(): Promise<void> {
    try {
      await firstValueFrom(this.#http.get(`${API_BASE}/session`));
    } catch {
      /* offline or signed out: the next call reports */
    }
  }
}

/** Adds the device report to every API call, the sync worker's included. */
export const deviceReportInterceptor: HttpInterceptorFn = (req, next) => {
  if (!req.url.startsWith(API_BASE)) return next(req);
  const report = inject(DeviceReport);
  return next(req.clone({ setHeaders: reportHeaders(report.state(), Date.now()) }));
};
