import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../api/api';
import type { OutboxEntry } from '../store/live-db';
import type { CommandResponse, CommandTransport } from './sync-worker';

/** Posts queued commands through HttpClient, so the XSRF header is added like on any other write (ADR 0015 S1). */
@Injectable({ providedIn: 'root' })
export class HttpTransport implements CommandTransport {
  readonly #http = inject(HttpClient);

  async post(entry: OutboxEntry, headers: Record<string, string>): Promise<CommandResponse> {
    try {
      const res = await firstValueFrom(
        this.#http.post(`${API_BASE}${entry.path}`, entry.body ?? null, {
          headers,
          observe: 'response',
        }),
      );
      return { status: res.status, body: res.body };
    } catch (e) {
      if (e instanceof HttpErrorResponse) return { status: e.status, body: e.error };
      return { status: 0 };
    }
  }
}
