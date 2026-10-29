import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../api/api';

/**
 * Who is signed in on this device. No session = the read-only snapshot tour (S22).
 * Part 2 of this step caches the last session on the device, so the app also opens offline.
 */
@Injectable({ providedIn: 'root' })
export class SessionService {
  readonly #http = inject(HttpClient);
  readonly session = signal<Session | null>(null);
  readonly staffId = computed(() => this.session()?.staffId ?? null);
  readonly mode = computed(() => (this.staffId() ? 'live' : 'tour'));

  /** 401 clears the session; no response keeps the current one. */
  async refresh(): Promise<void> {
    try {
      this.session.set(await firstValueFrom(this.#http.get<Session>(`${API_BASE}/session`)));
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 401) this.session.set(null);
    }
  }
}
