import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { DOCUMENT } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  Injector,
  afterNextRender,
  inject,
  signal,
} from '@angular/core';
import { Router } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Session } from '../../core/api/api';
import { DemoInfoService, demoStartFor } from '../../core/session/demo-info';
import { deviceLabel, homeFor } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import { EdPulse, type PulseCounts, pulseCounts } from '../../ui/ed-pulse';
import { DeviceCode } from './device-code';
import { SignInForm } from './sign-in-form';

/** How often the pulse asks again: slow and calm, it is context, not a monitor. */
const PULSE_EVERY_MS = 30_000;
/** The kinds of device GET /pulse answers (PulseEndpoints). */
const ED_DEVICES = ['tablet', 'desk', 'workstation'];

/**
 * S1 route (docs/design/DESIGN.md §Sign-in): a split layout, the product panel with this ED's pulse on the left and the
 * shift sign-in on the right; then the role's home screen.
 */
@Component({
  selector: 'th-sign-in-page',
  imports: [SignInForm, DeviceCode, EdPulse],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div class="split">
      <header class="side" data-theme="dark">
        <span class="brand">
          <svg class="mark" viewBox="0 0 32 32" aria-hidden="true">
            <rect width="32" height="32" rx="7" fill="currentColor" />
            <path
              d="M6 17h5l2.5-6 4 11 2.5-5H26"
              stroke="var(--accent)"
              stroke-width="2.5"
              stroke-linejoin="round"
              fill="none"
              stroke-linecap="round"
            />
          </svg>
          <span class="name">TriageHub</span>
          <span class="synthetic-tag" title="Synthetic data · demo only, not for clinical use"
            >Synthetic</span
          >
        </span>
        @if (pulse(); as counts) {
          <th-ed-pulse class="pulse" [counts]="counts" />
        }
        <p class="device">
          @if (device()) {
            <span>{{ device() }}</span>
          }
          <span>Kerala ED triage trial · G.O. 998/2020</span>
        </p>
      </header>
      <main class="main">
        @if (unknownDevice()) {
          <th-device-code (connected)="deviceConnected()" />
        } @else {
          <th-sign-in-form (signedIn)="go($event)" />
        }
      </main>
    </div>
  `,
  styles: `
    :host {
      display: block;
      min-height: 100dvh;
    }
    .split {
      display: grid;
      grid-template-columns: minmax(360px, 2fr) 3fr;
      min-height: 100dvh;
    }
    .side {
      display: flex;
      flex-direction: column;
      gap: 32px;
      padding: 40px 48px;
      background: var(--accent);
      color: var(--foreground);
    }
    .brand {
      display: inline-flex;
      align-items: center;
      gap: 12px;
    }
    .mark {
      width: 32px;
      height: 32px;
      color: var(--primary);
    }
    .name {
      font-size: 1.25rem;
      font-weight: 600;
      letter-spacing: -0.01em;
    }
    .pulse {
      max-width: 440px;
      margin-top: clamp(32px, 12vh, 120px);
      --border: rgb(255 255 255 / 0.12);
    }
    .device {
      display: grid;
      gap: 4px;
      margin-top: auto;
      font-size: var(--density-small);
      color: var(--muted-foreground);
    }
    .device span:first-child {
      color: var(--foreground);
      font-weight: 600;
    }
    .main {
      display: flex;
      align-items: center;
      padding: 48px clamp(24px, 8vw, 128px);
      background: var(--card);
    }
    @media (max-width: 900px) {
      .split {
        grid-template-columns: 1fr;
        grid-template-rows: auto 1fr;
      }
      .side {
        gap: 16px;
        padding: 20px 24px;
      }
      .pulse {
        margin-top: 0;
        max-width: none;
      }
      .device {
        display: none;
      }
      .main {
        align-items: flex-start;
        padding: 32px 24px;
      }
    }
  `,
})
export class SignInPage {
  readonly #router = inject(Router);
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #demo = inject(DemoInfoService);
  readonly #document = inject(DOCUMENT);
  readonly #injector = inject(Injector);
  protected readonly pulse = signal<PulseCounts | null>(null);
  protected readonly device = signal('');
  protected readonly unknownDevice = this.#session.unknownDevice;
  #unavailable = false;

  constructor() {
    void this.#session.roster().then((r) => this.device.set(deviceLabel(r.at(-1)?.session)));
    // After the first server check, so a TV that opens here first never asks for anything but its own feed.
    let timer: ReturnType<typeof setInterval> | undefined;
    let gone = false;
    void this.#session.checked.then(async () => {
      if (gone) return;
      // A demo stack sends a signed-out visitor to its start page (one button per screen); production has no such page.
      // Asked only when nobody is signed in: a TV that opens here never asks for anything but its own feed.
      const signedOut = !this.#session.session();
      const start = signedOut
        ? demoStartFor(this.#router.url, null, await this.#demo.load())
        : null;
      if (start) return this.#document.location.replace(start);
      if (gone) return;
      void this.#readPulse();
      timer = setInterval(() => void this.#readPulse(), PULSE_EVERY_MS);
    });
    inject(DestroyRef).onDestroy(() => {
      gone = true;
      clearInterval(timer);
    });
  }

  protected deviceConnected(): void {
    this.#session.deviceConnected();
    // The focused code field is gone: go on in the form that takes its place.
    afterNextRender(
      () => this.#document.querySelector<HTMLElement>('th-sign-in-form input')?.focus(),
      { injector: this.#injector },
    );
  }

  protected go(session: Session): void {
    void this.#router.navigateByUrl(homeFor(session));
  }

  /** Counts and longest waits only, from this device's site; none (the mark alone) when this device cannot read them. */
  async #readPulse(): Promise<void> {
    // Counts are for the ED's own devices. A central team's laptop and a TV may not read them, so they never ask.
    const kind = this.#session.deviceKind();
    if (kind && !ED_DEVICES.includes(kind)) return;
    if (this.#unavailable) return;
    try {
      this.pulse.set(
        pulseCounts(await firstValueFrom(this.#http.get<unknown>(`${API_BASE}/pulse`))),
      );
    } catch (err) {
      this.pulse.set(null);
      // No such endpoint, or no counts for this kind of device (the kind was not known): stop asking; the mark stays alone.
      if (err instanceof HttpErrorResponse && (err.status === 404 || err.status === 403))
        this.#unavailable = true;
    }
  }
}
