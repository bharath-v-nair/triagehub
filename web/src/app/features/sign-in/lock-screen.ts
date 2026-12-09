import { DatePipe } from '@angular/common';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { LockService, type ResumeResult } from '../../core/lock/lock.service';
import { initials, roleLabel } from '../../core/session/roles';
import { DemoInfoService } from '../../core/session/demo-info';
import { type RosterEntry, SessionService } from '../../core/session/session.service';
import { PinPad } from '../../ui/pin-pad';
import { SignInForm } from './sign-in-form';

/** S1 lock screen: patient data hidden; resume with name + PIN, or a full shift sign-in (ADR 0009, LLD §4.6). */
@Component({
  selector: 'th-lock-screen',
  imports: [SignInForm, PinPad, DatePipe],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <section class="h-full overflow-auto" aria-labelledby="lock-title">
      @if (fullSignIn()) {
        <div class="max-w-5xl mx-auto px-6 py-8 grid justify-items-center gap-4">
          <div class="panel p-8 w-full max-w-xl grid justify-items-center">
            <th-sign-in-form [embedded]="true" (signedIn)="afterSignIn()" />
          </div>
          <button type="button" class="btn btn-ghost" (click)="fullSignIn.set(false)">
            Back to names
          </button>
        </div>
      } @else if (chosen(); as who) {
        <div class="max-w-4xl mx-auto px-6 py-8">
          <div class="panel p-8 grid grid-cols-2 gap-10 items-start">
            <div>
              <h2 id="lock-title" class="sr-only">Locked · patient data hidden</h2>
              <button type="button" class="btn btn-ghost min-h-12 -ml-3" (click)="choose(null)">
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
                Back to names
              </button>
              <div class="flex items-center gap-4 mt-4">
                <span class="avatar w-16 h-16 text-2xl" aria-hidden="true">{{
                  initialsOf(who)
                }}</span>
                <div>
                  <p class="text-2xl font-semibold">{{ who.session.displayName }}</p>
                  <p class="text-muted-foreground">
                    {{ role(who) }} · signed in since {{ who.signedInAt | date: 'HH:mm' }}
                  </p>
                </div>
              </div>
              <h3 class="text-xl mt-8" [id]="'pin-title'">
                {{ result() === 'blocked' ? 'PIN blocked' : 'Enter your PIN' }}
              </h3>
              @if (demoPin(); as pin) {
                <p class="demo-pin mt-2">Demo PIN: <strong>{{ pin }}</strong></p>
              }
            </div>
            <form (submit)="resume($event, who)" novalidate>
              <th-pin-pad
                label="PIN"
                inputId="lock-pin"
                [(value)]="pin"
                [error]="result() === 'wrong'"
                [disabled]="busy() || result() === 'blocked'"
              >
                <div class="mt-5" aria-live="polite">
                  @switch (result()) {
                    @case ('wrong') {
                      <div class="alert" data-tone="critical" role="alert">
                        <div>
                          <div class="alert-title">Wrong PIN</div>
                          Try again.
                          @if (triesLeft() !== null) {
                            {{ triesLeft() }} {{ triesLeft() === 1 ? 'try' : 'tries' }} left, then
                            {{ who.session.displayName }} needs a full shift sign-in.
                          }
                        </div>
                      </div>
                    }
                    @case ('blocked') {
                      <div class="alert" data-tone="critical" role="alert">
                        <div>
                          <div class="alert-title">PIN blocked after 5 wrong tries</div>
                          Sign in with your username and password to set a new PIN. The attempts are
                          recorded.
                        </div>
                      </div>
                      <button
                        type="button"
                        class="btn btn-primary btn-lg mt-4"
                        (click)="fullSignIn.set(true)"
                      >
                        Shift sign-in
                      </button>
                    }
                    @case ('no_shift') {
                      <div class="alert" data-tone="warning" role="alert">
                        <div>
                          {{ who.session.displayName }} has no open shift on this device. Use shift
                          sign-in.
                        </div>
                      </div>
                      <button
                        type="button"
                        class="btn btn-primary btn-lg mt-4"
                        (click)="fullSignIn.set(true)"
                      >
                        Shift sign-in
                      </button>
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
                </div>
              </th-pin-pad>
              <button
                type="submit"
                class="btn btn-primary btn-lg btn-block mt-6"
                [disabled]="busy() || result() === 'blocked' || pin().length !== 4"
              >
                Resume
              </button>
            </form>
          </div>
        </div>
      } @else {
        <div class="max-w-3xl mx-auto px-6 py-8">
          <div class="panel p-8">
            <div class="flex items-center gap-3">
              <span
                class="inline-flex items-center justify-center w-11 h-11 rounded-full bg-muted"
                aria-hidden="true"
              >
                <svg
                  viewBox="0 0 24 24"
                  class="w-6 h-6"
                  fill="none"
                  stroke="currentColor"
                  stroke-width="2"
                  stroke-linecap="round"
                  stroke-linejoin="round"
                >
                  <rect x="4" y="10" width="16" height="11" rx="2" />
                  <path d="M8 10V7a4 4 0 0 1 8 0v3" />
                </svg>
              </span>
              <div>
                <h2 id="lock-title" class="text-2xl">Locked · patient data hidden</h2>
              </div>
            </div>
            @if (roster().length) {
              <h3 class="mt-8 mb-3 font-semibold">Tap your name to resume</h3>
              @if (demoPin(); as pin) {
                <p class="demo-pin mb-3">Demo PIN: <strong>{{ pin }}</strong></p>
              }
              <ul
                class="grid gap-3"
                [class.grid-cols-3]="roster().length > 2"
                [class.grid-cols-2]="roster().length <= 2"
              >
                @for (r of roster(); track r.session.staffId) {
                  <li>
                    <button
                      type="button"
                      class="w-full text-left panel p-4 min-h-20 flex items-center gap-3 hover:bg-muted"
                      (click)="choose(r)"
                    >
                      <span class="avatar w-12 h-12 text-lg" aria-hidden="true">{{
                        initialsOf(r)
                      }}</span>
                      <span>
                        <span class="block font-semibold text-lg">{{ r.session.displayName }}</span>
                        <span class="block text-muted-foreground text-sm"
                          >{{ role(r) }} · since {{ r.signedInAt | date: 'HH:mm' }}</span
                        >
                      </span>
                    </button>
                  </li>
                }
              </ul>
            } @else {
              <div class="mt-8 panel p-6">
                <p class="font-semibold">Nobody is signed in on this device this shift.</p>
              </div>
            }
            <div class="mt-8 flex flex-wrap items-center gap-3">
              <button type="button" class="btn btn-outline btn-lg" (click)="fullSignIn.set(true)">
                Someone else? Shift sign-in
              </button>
            </div>
          </div>
        </div>
      }
    </section>
  `,
  styles: `
    :host {
      display: block;
      height: 100%;
    }
    .demo-pin {
      color: var(--muted-foreground);
    }
    .demo-pin strong {
      font-family: var(--font-mono);
      letter-spacing: 0.12em;
      color: var(--foreground);
    }
    .avatar {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      flex: none;
      border-radius: 999px;
      background: var(--secondary);
      font-weight: 600;
    }
  `,
})
export class LockScreen {
  readonly #lock = inject(LockService);
  readonly #session = inject(SessionService);
  readonly #demo = inject(DemoInfoService);
  /** Demo stacks only (GET /dev/info); production has no such route, so nothing shows. */
  protected readonly demoPin = computed(() => this.#demo.info()?.pin ?? null);
  protected readonly roster = signal<RosterEntry[]>([]);
  protected readonly chosen = signal<RosterEntry | null>(null);
  protected readonly pin = signal('');
  protected readonly result = signal<ResumeResult | null>(null);
  protected readonly triesLeft = signal<number | null>(null);
  protected readonly busy = signal(false);
  protected readonly fullSignIn = signal(false);

  constructor() {
    void this.#session.roster().then((r) => this.roster.set(r));
    void this.#demo.load();
  }

  protected role(r: RosterEntry): string {
    return roleLabel(r.session);
  }

  protected initialsOf(r: RosterEntry): string {
    return initials(r.session.displayName ?? '');
  }

  protected choose(r: RosterEntry | null): void {
    this.chosen.set(r);
    this.pin.set('');
    this.result.set(null);
  }

  protected async resume(e: Event, who: RosterEntry): Promise<void> {
    e.preventDefault();
    const staffId = who.session.staffId;
    if (!staffId || this.busy() || this.pin().length !== 4) return;
    this.busy.set(true);
    try {
      // The resumed person becomes the author of new commands before any patient data shows.
      const result = await this.#lock.resume(staffId, this.pin(), () =>
        this.#session.adopt(who.session),
      );
      this.pin.set('');
      this.triesLeft.set(await this.#lock.triesLeft(staffId));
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
