import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, input, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../../core/api/api';
import { LockService } from '../../core/lock/lock.service';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { PinPad } from '../../ui/pin-pad';
import { type SignInProblem, signInProblem } from './sign-in-problem';

const PIN = /^[0-9]{4}$/;

/**
 * S1 shift sign-in, once per shift on this device (ADR 0009). Step 1 takes the username and password; step 2 sets the
 * PIN on a keypad. Both go in one POST /session, so a wrong password is reported after the PIN step and sends the user
 * back to step 1 (a failure never says which part was wrong). Central roles give an authenticator code and skip step 2.
 */
@Component({
  selector: 'th-sign-in-form',
  imports: [PinPad, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (step() === 'credentials') {
      <section class="form" aria-labelledby="signin-title">
        @if (embedded()) {
          <h2 id="signin-title" class="page-title">Sign in for your shift</h2>
        } @else {
          <h1 id="signin-title" class="page-title">Sign in for your shift</h1>
        }
        <p class="lead">Once per shift on this device. Then a 4-digit PIN resumes it.</p>
        <div class="who" role="group" aria-label="Who is signing in">
          <button
            type="button"
            class="who-option"
            [attr.aria-pressed]="!centralMode()"
            (click)="centralMode.set(false)"
          >
            Site staff
          </button>
          <button
            type="button"
            class="who-option"
            [attr.aria-pressed]="centralMode()"
            (click)="centralMode.set(true)"
          >
            Central team
          </button>
        </div>
        @switch (problem()) {
          @case ('not-recognised') {
            <div class="alert" data-tone="critical" role="alert">
              <div>
                <div class="alert-title">Username or password not recognised</div>
                Check Caps Lock and try again. The ED in-charge or system admin can reset a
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
                Nothing was changed. Try again in a minute; staff already signed in can resume with
                their PIN.
              </div>
            </div>
          }
        }
        <form class="fields" (submit)="next($event)" novalidate>
          <div>
            <label class="label" for="si-user">Username</label>
            <input
              class="input"
              id="si-user"
              autocomplete="username"
              autocapitalize="none"
              spellcheck="false"
              [value]="userName()"
              (input)="userName.set(value($event))"
            />
          </div>
          <div>
            <label class="label" for="si-pass">Password</label>
            <div class="with-action">
              <input
                class="input"
                id="si-pass"
                [type]="showPassword() ? 'text' : 'password'"
                autocomplete="current-password"
                [value]="password()"
                (input)="password.set(value($event))"
              />
              <button
                type="button"
                class="btn btn-ghost reveal"
                [attr.aria-label]="showPassword() ? 'Hide password' : 'Show password'"
                [attr.aria-pressed]="showPassword()"
                (click)="showPassword.set(!showPassword())"
              >
                <svg [thIcon]="showPassword() ? 'eyeOff' : 'eye'"></svg>
              </button>
            </div>
          </div>
          @if (centralMode()) {
            <div>
              <label class="label" for="si-totp">Authenticator code</label>
              <input
                class="input num code"
                id="si-totp"
                inputmode="numeric"
                maxlength="6"
                autocomplete="one-time-code"
                aria-describedby="si-totp-hint"
                [attr.aria-invalid]="totpError() || null"
                [value]="totp()"
                (input)="totp.set(value($event)); totpError.set(false)"
              />
              @if (totpError()) {
                <p class="field-error" id="si-totp-hint">
                  <svg thIcon="alert"></svg>Enter the 6 digits from your authenticator app.
                </p>
              } @else {
                <p class="hint" id="si-totp-hint">6 digits from your authenticator app.</p>
              }
            </div>
          }
          <button type="submit" class="btn btn-primary btn-lg btn-block" [disabled]="busy()">
            {{ centralMode() ? (busy() ? 'Signing in…' : 'Sign in') : 'Continue' }}
          </button>
        </form>
      </section>
    } @else {
      <section class="form" aria-labelledby="pin-title">
        <button type="button" class="btn btn-ghost back" (click)="back()">
          <svg thIcon="arrowLeft"></svg>
          Back
        </button>
        <p class="lead">
          Signing in as <strong class="text-foreground">{{ userName() }}</strong>
        </p>
        @if (embedded()) {
          <h2 id="pin-title" class="page-title">Set a 4-digit PIN for this device</h2>
        } @else {
          <h1 id="pin-title" class="page-title">Set a 4-digit PIN for this device</h1>
        }
        <p class="lead" id="si-pin-hint">
          Step 2 of 2. It resumes this device for this shift. Avoid 1234 and 0000.
        </p>
        <form class="pin" (submit)="submit($event)" novalidate>
          <th-pin-pad
            label="PIN for this device"
            inputId="si-pin"
            describedBy="si-pin-hint"
            [(value)]="pin"
            [disabled]="busy()"
          />
          <button
            type="submit"
            class="btn btn-primary btn-lg btn-block"
            [disabled]="busy() || !pinComplete()"
          >
            {{ busy() ? 'Signing in…' : pinComplete() ? 'Sign in' : 'Enter 4 digits' }}
          </button>
        </form>
      </section>
    }
  `,
  styles: `
    :host {
      display: block;
      width: 100%;
      max-width: 400px;
    }
    .form {
      display: grid;
      gap: 16px;
    }
    .lead {
      color: var(--muted-foreground);
    }
    .page-title + .lead {
      margin-top: -8px;
    }
    .who {
      display: grid;
      grid-template-columns: 1fr 1fr;
      gap: 4px;
      padding: 4px;
      margin-top: 8px;
      border-radius: var(--radius);
      background: var(--muted);
    }
    .who-option {
      min-height: 40px;
      border: 0;
      border-radius: var(--radius-sm);
      background: transparent;
      color: var(--muted-foreground);
      font-weight: 600;
      cursor: pointer;
      transition:
        background-color var(--duration-fast) var(--ease),
        color var(--duration-fast) var(--ease);
    }
    .who-option[aria-pressed='true'] {
      background: var(--card);
      color: var(--foreground);
      box-shadow: 0 0 0 1px var(--border);
    }
    .fields {
      display: grid;
      gap: 16px;
      margin-top: 8px;
    }
    .fields .input {
      min-height: 48px;
    }
    .with-action {
      position: relative;
    }
    .with-action .input {
      padding-right: 52px;
    }
    .reveal {
      position: absolute;
      top: 4px;
      right: 4px;
      min-height: 40px;
      width: 44px;
      padding: 0;
      color: var(--muted-foreground);
    }
    @media (pointer: coarse) {
      .who-option {
        min-height: 48px;
      }
      .reveal {
        top: 0;
        right: 0;
        min-height: 48px;
        width: 48px;
      }
      .back {
        min-height: 48px;
      }
    }
    .code {
      letter-spacing: 0.3em;
      max-width: 200px;
    }
    .fields .btn-primary {
      margin-top: 8px;
    }
    .back {
      justify-self: start;
      margin-left: -12px;
    }
    .pin {
      display: grid;
      gap: 24px;
      margin-top: 8px;
    }
  `,
})
export class SignInForm {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #lock = inject(LockService);
  readonly signedIn = output<Session>();

  protected readonly step = signal<'credentials' | 'pin'>('credentials');
  protected readonly userName = signal('');
  protected readonly password = signal('');
  protected readonly showPassword = signal(false);
  protected readonly pin = signal('');
  protected readonly totp = signal('');
  /** Central roles sign in with an authenticator code instead of setting a PIN (ADR 0009). */
  protected readonly centralMode = signal(false);
  protected readonly totpError = signal(false);
  /** Inside the lock screen, under the shell's own h1: the form's headings step down to h2. */
  readonly embedded = input(false);
  protected readonly problem = signal<SignInProblem | null>(null);
  protected readonly busy = signal(false);

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected pinComplete(): boolean {
    return PIN.test(this.pin());
  }

  protected next(e: Event): void {
    e.preventDefault();
    if (this.centralMode()) {
      // The code's shape is checked here (it says nothing about the credentials); the server checks the rest.
      if (!/^[0-9]{6}$/.test(this.totp())) {
        this.totpError.set(true);
        return;
      }
      void this.#send({
        userName: this.userName(),
        password: this.password(),
        totp: this.totp(),
      });
      return;
    }
    this.problem.set(null);
    this.pin.set('');
    this.step.set('pin');
  }

  protected back(): void {
    this.pin.set('');
    this.step.set('credentials');
  }

  protected submit(e: Event): void {
    e.preventDefault();
    if (!this.pinComplete()) return;
    void this.#send({ userName: this.userName(), password: this.password(), pin: this.pin() });
  }

  async #send(body: { userName: string; password: string; pin?: string; totp?: string }) {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      const session = await firstValueFrom(
        this.#http.post<Session>(`${API_BASE}/session`, body, {
          headers: { 'X-User-Activity': '1' },
        }),
      );
      if (body.pin && session.staffId) await this.#lock.rememberPin(session.staffId, body.pin);
      await this.#session.adopt(session);
      this.password.set('');
      this.pin.set('');
      this.signedIn.emit(session);
    } catch (err) {
      this.problem.set(signInProblem(err instanceof HttpErrorResponse ? err.status : 0));
      this.pin.set('');
      this.step.set('credentials');
    } finally {
      this.busy.set(false);
    }
  }
}
