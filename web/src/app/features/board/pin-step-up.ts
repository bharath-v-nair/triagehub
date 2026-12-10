import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';

/** The server's answer to the step-up; `offline` when no answer about the PIN came back (no response, 5xx, 429). */
export type PinStepUpResult = 'ok' | 'wrong' | 'blocked' | 'signed_out' | 'offline';

/**
 * The doctor's PIN again before a death (ADR 0027 §2): POST /session/confirm-pin leaves a one-use, 2-minute confirmation on
 * the server, which the death command then takes. Online only, sent straight away and never queued, so the PIN is never
 * stored on this device. No answer means no death recorded here (fail safe: the patient stays on the boards as living).
 */
@Injectable({ providedIn: 'root' })
export class PinStepUp {
  readonly #http = inject(HttpClient);

  async confirm(pin: string): Promise<PinStepUpResult> {
    try {
      await firstValueFrom(
        this.#http.post(
          `${API_BASE}/session/confirm-pin`,
          { pin },
          { headers: { 'X-User-Activity': '1' } },
        ),
      );
      return 'ok';
    } catch (e) {
      if (e instanceof HttpErrorResponse && e.status === 423) return 'blocked';
      if (e instanceof HttpErrorResponse && e.status === 401) return 'signed_out';
      if (e instanceof HttpErrorResponse && (e.status === 403 || e.status === 400)) return 'wrong';
      return 'offline';
    }
  }
}
