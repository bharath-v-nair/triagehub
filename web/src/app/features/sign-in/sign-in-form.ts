import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../../core/api/api';
import { LockService } from '../../core/lock/lock.service';
import { SessionService } from '../../core/session/session.service';
import { type SignInProblem, signInProblem } from './sign-in-problem';

const PIN = /^[0-9]{4}$/;
const TOTP = /^[0-9]{6}$/;

/** S1 shift sign-in: once per shift on this device; sets the PIN used to resume (ADR 0009). */
@Component({
  selector: 'th-sign-in-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <form class="panel form" (submit)="submit($event)" novalidate aria-labelledby="signin-title">
      <h2 id="signin-title">Shift sign-in</h2>
      <p class="hint">
        Once per shift on this device. Your PIN then resumes the screen in seconds.
      </p>
      @switch (problem()) {
        @case ('not-recognised') {
          <div class="alert" data-tone="critical" role="alert">
            <div>
              <div class="alert-title">Username, password or PIN not recognised</div>
              Check Caps Lock and try again. The ED in-charge or the system admin can reset a
              password.
            </div>
          </div>
        }
        @case ('too-many') {
          <div class="alert" data-tone="warning" role="alert">
            <div>Too many tries. Wait a minute, then try again.</div>
          </div>
        }
        @case ('not-responding') {
          <div class="alert" data-tone="warning" role="alert">
            <div>
              <div class="alert-title">The sign-in service is not responding</div>
              Nothing was checked or changed. Try again in a minute; staff already signed in can
              resume with their PIN.
            </div>
          </div>
        }
      }
      <div>
        <label class="label" for="si-user">Username</label>
        <input
          class="input"
          id="si-user"
          autocomplete="username"
          [value]="userName()"
          (input)="userName.set(value($event))"
        />
      </div>
      <div>
        <label class="label" for="si-pass">Password</label>
        <input
          class="input"
          id="si-pass"
          type="password"
          autocomplete="current-password"
          [value]="password()"
          (input)="password.set(value($event))"
        />
      </div>
      <div>
        <label class="label" for="si-pin">PIN for this device</label>
        <input
          class="input num"
          id="si-pin"
          type="password"
          inputmode="numeric"
          maxlength="4"
          autocomplete="off"
          [attr.aria-invalid]="pinError() ? 'true' : null"
          [attr.aria-describedby]="pinError() ? 'si-pin-err' : 'si-pin-hint'"
          [value]="pin()"
          (input)="pin.set(value($event))"
        />
        @if (pinError()) {
          <p class="field-error" id="si-pin-err">Enter a 4-digit PIN</p>
        } @else {
          <p class="hint" id="si-pin-hint">
            4 digits, this device and this shift only. Avoid 1234 and 0000.
          </p>
        }
      </div>
      <details>
        <summary>Central role (authenticator code instead of a PIN)</summary>
        <label class="label" for="si-totp">Authenticator code</label>
        <input
          class="input num"
          id="si-totp"
          inputmode="numeric"
          maxlength="6"
          autocomplete="one-time-code"
          [value]="totp()"
          (input)="totp.set(value($event))"
        />
      </details>
      <button type="submit" class="btn btn-primary btn-lg btn-block" [disabled]="busy()">
        {{ busy() ? 'Signing in…' : 'Sign in' }}
      </button>
    </form>
  `,
  styles: `
    .form {
      display: grid;
      gap: 16px;
      padding: 24px;
      max-width: 32rem;
    }
    h2 {
      margin: 0;
      font-size: 24px;
    }
  `,
})
export class SignInForm {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #lock = inject(LockService);
  readonly signedIn = output<Session>();

  protected readonly userName = signal('');
  protected readonly password = signal('');
  protected readonly pin = signal('');
  protected readonly totp = signal('');
  protected readonly pinError = signal(false);
  protected readonly problem = signal<SignInProblem | null>(null);
  protected readonly busy = signal(false);

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected async submit(e: Event): Promise<void> {
    e.preventDefault();
    const central = TOTP.test(this.totp());
    this.pinError.set(!central && !PIN.test(this.pin()));
    if (this.pinError() || this.busy()) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      const body = central
        ? { userName: this.userName(), password: this.password(), totp: this.totp() }
        : { userName: this.userName(), password: this.password(), pin: this.pin() };
      const session = await firstValueFrom(
        this.#http.post<Session>(`${API_BASE}/session`, body, {
          headers: { 'X-User-Activity': '1' },
        }),
      );
      if (!central && session.staffId) await this.#lock.rememberPin(session.staffId, this.pin());
      await this.#session.adopt(session);
      this.password.set('');
      this.pin.set('');
      this.signedIn.emit(session);
    } catch (err) {
      this.problem.set(signInProblem(err instanceof HttpErrorResponse ? err.status : 0));
    } finally {
      this.busy.set(false);
    }
  }
}
