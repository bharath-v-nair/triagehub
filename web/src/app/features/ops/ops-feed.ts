import { type HttpClient, HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import type { OpsDevice, OpsSummary } from './ops';

export type OpsState = 'loading' | 'ok' | 'offline' | 'error' | 'signin';
export const OPS_REFRESH_MS = 5_000;

const stateOf = (e: unknown): OpsState => {
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0 ? 'offline' : status === 401 || status === 403 ? 'signin' : 'error';
};

/**
 * Polls `GET /ops/summary` and `GET /ops/devices` every 5 s while the tab is visible. Polls carry no X-User-Activity, so an
 * unattended ops laptop still locks after 15 min (ADR 0009). A failed poll keeps the last figures and says how old they are.
 */
export class OpsFeed {
  readonly summary = signal<OpsSummary | null>(null);
  readonly devices = signal<OpsDevice[]>([]);
  readonly state = signal<OpsState>('loading');
  readonly fetchedAt = signal<number | null>(null);
  #timer: ReturnType<typeof setInterval> | undefined;
  #busy = false;
  readonly #visible = () => {
    if (document.visibilityState === 'visible') void this.refresh();
  };

  constructor(
    private readonly http: HttpClient,
    private readonly now: () => number = Date.now,
  ) {}

  start(): void {
    void this.refresh();
    this.#timer = setInterval(() => {
      if (document.visibilityState === 'visible') void this.refresh();
    }, OPS_REFRESH_MS);
    document.addEventListener('visibilitychange', this.#visible);
  }

  stop(): void {
    clearInterval(this.#timer);
    document.removeEventListener('visibilitychange', this.#visible);
  }

  async refresh(): Promise<void> {
    if (this.#busy) return;
    this.#busy = true;
    try {
      const [summary, devices] = await Promise.all([
        firstValueFrom(this.http.get<OpsSummary>(`${API_BASE}/ops/summary`)),
        firstValueFrom(this.http.get<OpsDevice[]>(`${API_BASE}/ops/devices`)),
      ]);
      this.summary.set(summary);
      this.devices.set(devices);
      this.fetchedAt.set(this.now());
      this.state.set('ok');
    } catch (e) {
      this.state.set(stateOf(e));
    } finally {
      this.#busy = false;
    }
  }
}
