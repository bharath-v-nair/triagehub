import { type HttpClient, HttpErrorResponse } from '@angular/common/http';
import { signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';

/** The two TVs (ADR 0016, ADR 0019 §10); the server binds a code only as the kind that asked for it. */
export type ScreenKind = 'display' | 'wall_board';
export type PairingState = 'starting' | 'waiting' | 'paired' | 'failed';
interface Started {
  pairingId?: string;
  code?: string;
  pollSecret?: string;
}

/** "482913" → "482 913": read aloud or typed in two halves. */
export const spaced = (code: string) =>
  code.length === 6 ? `${code.slice(0, 3)} ${code.slice(3)}` : code;

/**
 * Pairing an unpaired TV (ADR 0009): it shows a six-digit code, an admin types it for the site, and the TV collects its device credential (an HttpOnly cookie) on its next poll. An expired or
 * unknown pairing starts over with a new code; a network error keeps the code and tries again.
 */
export class ScreenPairing {
  readonly code = signal<string | null>(null);
  readonly state = signal<PairingState>('starting');
  #pairing: Started | null = null;

  constructor(
    private readonly http: HttpClient,
    private readonly kind: () => ScreenKind,
  ) {}

  /** Asks for a new code. */
  async start(): Promise<void> {
    this.state.set('starting');
    try {
      const s = await firstValueFrom(
        this.http.post<Started>(`${API_BASE}/display/pairing`, { kind: this.kind() }),
      );
      this.#pairing = s;
      this.code.set(s.code ?? null);
      this.state.set(s.code ? 'waiting' : 'failed');
    } catch {
      this.#pairing = null;
      this.code.set(null);
      this.state.set('failed');
    }
  }

  /** One poll: true once paired. Starts over when the code has expired or was never known. */
  async poll(): Promise<boolean> {
    const p = this.#pairing;
    if (!p?.pairingId || !p.pollSecret) {
      await this.start();
      return false;
    }
    try {
      const res = await firstValueFrom(
        this.http.get(`${API_BASE}/display/pairing/${p.pairingId}`, {
          headers: { 'X-Pairing-Secret': p.pollSecret },
          observe: 'response',
        }),
      );
      if (res.status === 200) {
        this.state.set('paired');
        return true;
      }
      return false;
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 404) await this.start();
      return false;
    }
  }
}
