import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import type { LiveState } from '../core/live/live-connection';

/** Connection and outbox state in one chip (LLD §3, kit `.status-chip`): text always present, never colour alone. */
@Component({
  selector: 'th-sync-status-chip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <span
      class="status-chip"
      [attr.data-status]="alarm() ? 'unsynced' : state()"
      role="status"
      aria-live="polite"
    >
      <span class="dot" aria-hidden="true"></span>{{ label() }}
      @if (pending() > 0) {
        <span> · {{ pending() }} to send</span>
      }
      @if (conflicts() > 0) {
        <span> · {{ conflicts() }} conflict{{ conflicts() === 1 ? '' : 's' }}</span>
      }
      @if (rejected() > 0) {
        <span> · {{ rejected() }} not accepted</span>
      }
    </span>
  `,
})
export class SyncStatusChip {
  readonly state = input.required<LiveState>();
  readonly pending = input(0);
  readonly conflicts = input(0);
  /** Commands the server refused as malformed (a bug): kept on the device. */
  readonly rejected = input(0);
  /** A clinical command unsynced for over 60 s: the chip turns to the critical style. */
  readonly alarm = input(false);
  readonly lastDataAt = input<number | null>(null);
  readonly now = input(Date.now());

  protected readonly label = computed(() => {
    switch (this.state()) {
      case 'live':
        return 'Live';
      case 'connecting':
        return 'Connecting to live server…';
      case 'polling':
        return 'Updates every 10 s';
      case 'offline': {
        const at = this.lastDataAt();
        if (at === null) return 'Offline';
        const minutes = Math.floor((this.now() - at) / 60_000);
        return minutes < 1
          ? 'Offline · data from just now'
          : `Offline · data from ${minutes} min ago`;
      }
    }
  });
}
