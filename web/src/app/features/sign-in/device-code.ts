import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';

type Problem = 'refused' | 'too-many' | 'not-responding';

/**
 * A browser the server does not know types the one-time code an admin made in Setup (ADR 0009). Nobody can sign in on it
 * before that, so it stands in place of the sign-in form.
 */
@Component({
  selector: 'th-device-code',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="form" aria-labelledby="device-title">
      <h1 id="device-title" class="page-title">Connect this device</h1>
      <p class="hint">
        TriageHub does not know this device yet. An admin makes a code for it in Setup, under
        Devices. On a TV, open /display (waiting room) or /wall (staff wall board) instead.
      </p>
      @if (problem(); as p) {
        <div
          class="alert"
          [attr.data-tone]="p === 'refused' ? 'critical' : 'warning'"
          role="alert"
          id="device-problem"
        >
          <div>
            @switch (p) {
              @case ('refused') {
                <div class="alert-title">This code was not accepted</div>
                A code works once and for 15 minutes. Check the digits, or ask for a new one.
              }
              @case ('too-many') {
                Too many tries. Wait a minute, then try again.
              }
              @case ('not-responding') {
                The server is not responding. The code was not checked. Try again in a minute.
              }
            }
          </div>
        </div>
      }
      <form class="fields" (submit)="connect($event)" novalidate>
        <div>
          <label class="label" for="device-code">Device code</label>
          <input
            id="device-code"
            class="input code"
            inputmode="numeric"
            autocomplete="one-time-code"
            maxlength="40"
            [value]="code()"
            [attr.aria-invalid]="problem() === 'refused' ? 'true' : null"
            [attr.aria-describedby]="problem() ? 'device-problem' : null"
            (input)="code.set($any($event.target).value)"
          />
        </div>
        <button
          type="submit"
          class="btn btn-primary btn-lg btn-block"
          [disabled]="busy() || !code().trim()"
        >
          {{ busy() ? 'Connecting…' : 'Connect' }}
        </button>
      </form>
    </section>
  `,
  styles: `
    :host {
      display: block;
      width: 100%;
      max-width: 440px;
    }
    .form,
    .fields {
      display: grid;
      gap: 16px;
    }
    .input {
      min-height: 48px;
    }
    .code {
      letter-spacing: 0.15em;
    }
  `,
})
export class DeviceCode {
  readonly #http = inject(HttpClient);
  readonly connected = output<void>();
  protected readonly code = signal('');
  protected readonly busy = signal(false);
  protected readonly problem = signal<Problem | null>(null);

  protected async connect(e: Event): Promise<void> {
    e.preventDefault();
    // Setup shows the digits in one run; people type them in groups.
    const code = this.code().replace(/\s/g, '');
    if (this.busy() || !code) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      await firstValueFrom(this.#http.post(`${API_BASE}/devices/enrol`, { code }));
      this.connected.emit();
    } catch (err) {
      const status = err instanceof HttpErrorResponse ? err.status : 0;
      this.problem.set(status === 429 ? 'too-many' : status === 400 ? 'refused' : 'not-responding');
    } finally {
      this.busy.set(false);
    }
  }
}
