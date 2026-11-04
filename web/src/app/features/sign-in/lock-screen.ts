import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { LockService, type ResumeResult } from '../../core/lock/lock.service';
import { type RosterEntry, SessionService } from '../../core/session/session.service';
import { SignInForm } from './sign-in-form';

/** S1 lock screen: patient data hidden; resume with name + PIN, or a full shift sign-in (ADR 0009, LLD §4.6). */
@Component({
  selector: 'th-lock-screen',
  imports: [SignInForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="lock" aria-labelledby="lock-title">
      <h2 id="lock-title" class="text-2xl">Locked · patient data hidden</h2>
      <p>
        Tap your name and enter your PIN to continue. Nothing is lost; drafts stay with their
        author.
      </p>
      @if (fullSignIn()) {
        <th-sign-in-form (signedIn)="afterSignIn()" />
        <button type="button" class="btn btn-ghost" (click)="fullSignIn.set(false)">
          Back to names
        </button>
      } @else if (chosen(); as who) {
        <form class="panel pin" (submit)="resume($event, who)" novalidate>
          <p class="who">{{ who.session.displayName }}</p>
          <label class="label" for="lock-pin">PIN</label>
          <input
            class="input num"
            id="lock-pin"
            type="password"
            inputmode="numeric"
            maxlength="4"
            autocomplete="off"
            [value]="pin()"
            (input)="pin.set(value($event))"
          />
          @switch (result()) {
            @case ('wrong') {
              <div class="alert" data-tone="critical" role="alert">
                <div>Wrong PIN. After 5 wrong tries a full shift sign-in is needed.</div>
              </div>
            }
            @case ('blocked') {
              <div class="alert" data-tone="critical" role="alert">
                <div>PIN blocked after 5 wrong tries. Sign in with your username and password.</div>
              </div>
            }
            @case ('unknown') {
              <div class="alert" data-tone="warning" role="alert">
                <div>
                  This PIN can't be checked offline on this device. Use shift sign-in when
                  connected.
                </div>
              </div>
            }
          }
          <button type="submit" class="btn btn-primary btn-lg btn-block" [disabled]="busy()">
            Resume
          </button>
          <button type="button" class="btn btn-ghost" (click)="choose(null)">Back to names</button>
        </form>
      } @else {
        <ul class="names">
          @for (r of roster(); track r.session.staffId) {
            <li>
              <button type="button" class="btn btn-outline btn-lg btn-block" (click)="choose(r)">
                {{ r.session.displayName }}
              </button>
            </li>
          } @empty {
            <li class="hint">Nobody is signed in on this device this shift.</li>
          }
        </ul>
        <button type="button" class="btn btn-secondary" (click)="fullSignIn.set(true)">
          Shift sign-in
        </button>
      }
    </section>
  `,
  styles: `
    .lock {
      display: grid;
      justify-items: center;
      gap: 16px;
      padding: 48px 16px;
      text-align: center;
    }
    h2 {
      margin: 0;
    }
    .names {
      list-style: none;
      padding: 0;
      margin: 0;
      display: grid;
      gap: 8px;
      min-width: 20rem;
    }
    .pin {
      display: grid;
      gap: 12px;
      padding: 24px;
      min-width: 20rem;
      text-align: left;
    }
    .who {
      font-size: 22px;
      font-weight: 600;
      margin: 0;
    }
  `,
})
export class LockScreen {
  readonly #lock = inject(LockService);
  readonly #session = inject(SessionService);
  protected readonly roster = signal<RosterEntry[]>([]);
  protected readonly chosen = signal<RosterEntry | null>(null);
  protected readonly pin = signal('');
  protected readonly result = signal<ResumeResult | null>(null);
  protected readonly busy = signal(false);
  protected readonly fullSignIn = signal(false);

  constructor() {
    void this.#session.roster().then((r) => this.roster.set(r));
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected choose(r: RosterEntry | null): void {
    this.chosen.set(r);
    this.pin.set('');
    this.result.set(null);
  }

  protected async resume(e: Event, who: RosterEntry): Promise<void> {
    e.preventDefault();
    const staffId = who.session.staffId;
    if (!staffId || this.busy()) return;
    this.busy.set(true);
    try {
      // The resumed person becomes the author of new commands before any patient data shows.
      const result = await this.#lock.resume(staffId, this.pin(), () =>
        this.#session.adopt(who.session),
      );
      this.pin.set('');
      this.result.set(result);
      if (result === 'ok') void this.#session.refresh();
    } finally {
      this.busy.set(false);
    }
  }

  protected afterSignIn(): Promise<void> {
    return this.#lock.unlockAfterSignIn();
  }
}
