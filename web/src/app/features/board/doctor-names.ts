import { HttpClient } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { SessionService } from '../../core/session/session.service';

interface OnShift {
  items?: { staffId?: string; displayName?: string }[];
}
const RETRY_MS = 60_000;

/**
 * Doctor names for "With" (ADR 0019 §3): the board and the patient view carry only the doctor's id, so names come from
 * `GET /staff/doctors-on-shift`, asked again (at most once a minute) when an id it does not know turns up. A doctor it
 * cannot name is still shown as a doctor: the patient has been taken either way.
 */
@Injectable({ providedIn: 'root' })
export class DoctorNames {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #names = signal<ReadonlyMap<string, string>>(new Map());
  #askedAt = -Infinity;
  #inflight: Promise<void> | null = null;

  /** The doctor's name, or null while unknown (asks the server again, at most once a minute). */
  name(id: string | null | undefined): string | null {
    if (!id) return null;
    const me = this.#session.session();
    if (me?.staffId === id && me.displayName) return me.displayName;
    const known = this.#names().get(id);
    if (!known) void this.load();
    return known ?? null;
  }

  load(): Promise<void> {
    if (this.#inflight || Date.now() - this.#askedAt < RETRY_MS)
      return this.#inflight ?? Promise.resolve();
    this.#askedAt = Date.now();
    this.#inflight = firstValueFrom(this.#http.get<OnShift>(`${API_BASE}/staff/doctors-on-shift`))
      .then((res) => {
        const next = new Map(this.#names());
        for (const d of res.items ?? [])
          if (d.staffId && d.displayName) next.set(d.staffId, d.displayName);
        this.#names.set(next);
      })
      .catch(() => undefined)
      .finally(() => (this.#inflight = null));
    return this.#inflight;
  }
}
