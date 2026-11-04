import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, inject, output, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../../core/api/api';
import { LockService } from '../../core/lock/lock.service';
import { SessionService } from '../../core/session/session.service';
import { PinPad } from '../../ui/pin-pad';
import { type SignInProblem, signInProblem } from './sign-in-problem';

const PIN = /^[0-9]{4}$/;
const TOTP = /^[0-9]{6}$/;

/**
 * S1 shift sign-in, once per shift on this device (ADR 0009). Step 1 takes the username and password; step 2 sets the
 * PIN on a keypad. Both go in one POST /session, so a wrong password is reported after the PIN step and sends the user
 * back to step 1 (a failure never says which part was wrong). Central roles give an authenticator code and skip step 2.
 */
@Component({
  selector: 'th-sign-in-form',
  imports: [PinPad],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (step() === 'credentials') {
      <section class="panel p-8 w-full max-w-xl" aria-labelledby="signin-title">
        <h2 id="signin-title" class="text-2xl">Shift sign-in</h2>
        <p class="text-muted-foreground mt-1">
          Once per shift. Then you set a 4-digit PIN to resume.
        </p>
        @switch (problem()) {
          @case ('not-recognised') {
            <div class="alert mt-5" data-tone="critical" role="alert">
              <div>
                <div class="alert-title">Username or password not recognised</div>
                Check Caps Lock and try again. Forgot your password? The ED in-charge or system
                admin can reset it.
              </div>
            </div>
          }
          @case ('too-many') {
            <div class="alert mt-5" data-tone="warning" role="alert">
              <div>Too many tries. Wait a minute, then try again.</div>
            </div>
          }
          @case ('not-responding') {
            <div class="alert mt-5" data-tone="warning" role="alert">
              <div>
                <div class="alert-title">The sign-in service is not responding</div>
                Nothing was checked or changed. Try again in a minute; staff already signed in can
                resume with their PIN.
              </div>
            </div>
          }
        }
        <form class="mt-6 space-y-5" (submit)="next($event)" novalidate>
          <div>
            <label class="label" for="si-user">Username</label>
            <input
              class="input h-12"
              id="si-user"
              autocomplete="username"
              [value]="userName()"
              (input)="userName.set(value($event))"
            />
          </div>
          <div>
            <label class="label" for="si-pass">Password</label>
            <div class="flex gap-2">
              <input
                class="input h-12"
                id="si-pass"
                [type]="showPassword() ? 'text' : 'password'"
                autocomplete="current-password"
                [value]="password()"
                (input)="password.set(value($event))"
              />
              <button
                type="button"
                class="btn btn-outline h-12 min-w-16"
                [attr.aria-label]="showPassword() ? 'Hide password' : 'Show password'"
                [attr.aria-pressed]="showPassword()"
                (click)="showPassword.set(!showPassword())"
              >
                {{ showPassword() ? 'Hide' : 'Show' }}
              </button>
            </div>
          </div>
          <details class="text-sm">
            <summary class="cursor-pointer text-muted-foreground min-h-12 flex items-center">
              Central role (authenticator code instead of a PIN)
            </summary>
            <label class="label mt-3" for="si-totp">Authenticator code</label>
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
            {{ central() ? (busy() ? 'Signing in…' : 'Sign in') : 'Continue' }}
          </button>
        </form>
      </section>
    } @else {
      <section
        class="panel p-8 w-full max-w-4xl grid grid-cols-2 gap-10 items-start"
        aria-labelledby="pin-title"
      >
        <div>
          <button type="button" class="btn btn-ghost min-h-12 -ml-3" (click)="back()">
            <svg
              viewBox="0 0 24 24"
              aria-hidden="true"
              fill="none"
              stroke="currentColor"
              stroke-width="2"
              stroke-linecap="round"
            >
              <path d="m15 6-6 6 6 6" />
            </svg>
            Back
          </button>
          <p class="text-muted-foreground mt-4">
            Signing in as <strong class="text-foreground">{{ userName() }}</strong>
          </p>
          <h2 id="pin-title" class="text-xl mt-6">Set a 4-digit PIN for this device</h2>
          <p class="text-muted-foreground mt-2" id="si-pin-hint">
            Step 2 of 2. Resumes this device, this shift. Avoid 1234 and 0000.
          </p>
        </div>
        <form (submit)="submit($event)" novalidate>
          <th-pin-pad
            label="PIN for this device"
            inputId="si-pin"
            describedBy="si-pin-hint"
            [(value)]="pin"
            [disabled]="busy()"
          />
          <button
            type="submit"
            class="btn btn-primary btn-lg btn-block mt-6"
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
      display: contents;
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
  protected readonly problem = signal<SignInProblem | null>(null);
  protected readonly busy = signal(false);

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected central(): boolean {
    return TOTP.test(this.totp());
  }

  protected pinComplete(): boolean {
    return PIN.test(this.pin());
  }

  protected next(e: Event): void {
    e.preventDefault();
    if (this.central()) {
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
