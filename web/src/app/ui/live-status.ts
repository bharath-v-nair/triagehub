import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { LiveState } from '../core/live/live-connection';
import { TipButton } from './tip-button';

/**
 * Connection and outbox state in the top bar (LLD §3; app frame feedback, 10 Nov). Live with nothing to send is a quiet
 * petrol dot; its sentence is the accessible name and the tooltip. Anything else keeps short words on screen beside
 * its shape (fail safe: a nurse must see stale data without hovering; DESIGN.md: system warnings carry words):
 *   ● live (filled petrol circle) · ○ connecting (ring) · ◐ polling (half) · ▲ offline (amber triangle) · ■ unsent alarm.
 * Connecting and polling are neutral (one accent: petrol means selected or live, never "not live").
 */
@Component({
  selector: 'th-live-status',
  changeDetection: ChangeDetectionStrategy.OnPush,
  // The shell gives a chip with words more room than the clock on narrow screens.
  host: { '[class.has-words]': '!!words()' },
  imports: [TipButton],
  template: `
    <!-- Label in name (WCAG 2.5.3): a degraded state is named by the words it shows; the sentence describes it. -->
    <th-tip-button
      [label]="words() || sentence()"
      [tip]="words() ? sentence() : ''"
      testId="live-status"
    >
      <span class="ls" [attr.data-state]="tone()" [class.quiet]="!words()">
        <span class="shape" aria-hidden="true"></span>
        @if (words()) {
          <span class="words">{{ words() }}</span>
        }
      </span>
    </th-tip-button>
    <!-- Announces a degraded state, and the return to live. -->
    <span class="sr-only" role="status">{{ words() || 'Live updates: connected' }}</span>
  `,
  styles: `
    :host {
      display: inline-flex;
      min-width: 0;
    }
    .ls {
      min-width: 0;
      max-width: 100%;
      overflow: hidden;
      display: inline-flex;
      align-items: center;
      gap: 8px;
      height: 30px;
      padding: 0 12px 0 10px;
      border: 1px solid var(--border);
      border-radius: 999px;
      background: var(--card);
      color: var(--foreground);
      font-size: var(--density-small);
      font-weight: 600;
      line-height: 1;
      white-space: nowrap;
    }
    /* A long queue line gives way before the page title; the whole sentence stays in the name and tooltip. */
    .words {
      overflow: hidden;
      text-overflow: ellipsis;
    }
    /* On a phone the two mild states show their shape only; offline and unsent work keep their words. */
    @media (max-width: 600px) {
      [data-state='connecting'] .words,
      [data-state='polling'] .words {
        display: none;
      }
    }
    .ls.quiet {
      padding: 0 9px;
      border-color: transparent;
      background: transparent;
    }
    .shape {
      flex: none;
      width: 10px;
      height: 10px;
      border-radius: 50%;
      background: var(--primary);
    }
    /* A soft halo that breathes, so "connected" reads as alive (DESIGN.md §Motion: the one live-dot exception). */
    [data-state='live'] .shape {
      position: relative;
    }
    [data-state='live'] .shape::after {
      content: '';
      position: absolute;
      inset: -4px;
      border-radius: 50%;
      background: var(--primary);
      opacity: 0.18;
      animation: ls-halo 2.4s cubic-bezier(0.2, 0, 0, 1) infinite;
    }
    @keyframes ls-halo {
      0%,
      100% {
        opacity: 0.22;
        transform: scale(1);
      }
      50% {
        opacity: 0.06;
        transform: scale(1.25);
      }
    }
    [data-state='connecting'],
    [data-state='polling'] {
      border-color: var(--border);
      color: var(--foreground);
      background: var(--muted);
    }
    [data-state='connecting'] .shape {
      background: transparent;
      border: 2px solid currentColor;
      animation: ls-breathe 2.4s cubic-bezier(0.2, 0, 0, 1) infinite;
    }
    [data-state='polling'] .shape {
      border: 2px solid currentColor;
      background: linear-gradient(90deg, currentColor 50%, transparent 50%);
    }
    [data-state='offline'] {
      border-color: var(--timer-due-soon-edge);
      color: var(--alert-warning-fg);
      background: var(--alert-warning-tint);
    }
    [data-state='offline'] .shape {
      width: 12px;
      height: 11px;
      border-radius: 0;
      background: currentColor;
      clip-path: polygon(50% 0, 100% 100%, 0 100%);
    }
    [data-state='unsynced'] {
      border-color: var(--alert-critical-fill);
      color: var(--alert-critical-ink);
      background: var(--alert-critical-fill);
    }
    [data-state='unsynced'] .shape {
      border-radius: 2px;
      background: currentColor;
    }
    @keyframes ls-breathe {
      0%,
      100% {
        opacity: 1;
      }
      50% {
        opacity: 0.35;
      }
    }
    @media (prefers-reduced-motion: reduce) {
      [data-state='connecting'] .shape,
      [data-state='live'] .shape::after {
        animation: none;
      }
    }
  `,
})
export class LiveStatus {
  readonly state = input.required<LiveState>();
  readonly pending = input(0);
  readonly conflicts = input(0);
  /** Commands the server refused as malformed (a bug): kept on the device. */
  readonly rejected = input(0);
  /** A clinical command unsynced for over 60 s: the critical style. */
  readonly alarm = input(false);
  readonly lastDataAt = input<number | null>(null);
  readonly now = input(Date.now());

  protected readonly tone = computed(() => (this.alarm() ? 'unsynced' : this.state()));

  readonly #offline = computed(() => {
    const at = this.lastDataAt();
    if (at === null) return 'Offline';
    const minutes = Math.floor((this.now() - at) / 60_000);
    return minutes < 1 ? 'Offline · data from just now' : `Offline · data from ${minutes} min ago`;
  });

  readonly #queue = computed(() => {
    const parts: string[] = [];
    if (this.pending() > 0) parts.push(`${this.pending()} to send`);
    const c = this.conflicts();
    if (c > 0) parts.push(`${c} conflict${c === 1 ? '' : 's'}`);
    if (this.rejected() > 0) parts.push(`${this.rejected()} not accepted`);
    return parts;
  });

  /** On screen: empty only when live with nothing waiting. */
  protected readonly words = computed(() => {
    const state = {
      live: '',
      connecting: 'Not live · connecting…',
      polling: 'Not live · every 10 s',
      offline: this.#offline(),
    }[this.state()];
    return [state, ...this.#queue()].filter(Boolean).join(' · ');
  });

  /** The accessible name and the tooltip: the whole sentence. */
  protected readonly sentence = computed(() => {
    const state = {
      live: 'Live updates: connected',
      connecting: 'Connecting to the live server…',
      polling: 'No live connection · checking for updates every 10 s',
      offline: this.#offline(),
    }[this.state()];
    const queue = this.#queue();
    const head = [state, ...queue].join(' · ');
    return this.state() === 'offline'
      ? `${head}. Work is saved on this device and sent when the connection returns.`
      : head;
  });
}
