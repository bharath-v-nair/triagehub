import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  signal,
} from '@angular/core';
import { RouterOutlet } from '@angular/router';
import { LiveConnection } from './core/live/live-connection';
import {
  ensurePersistentStorage,
  type StorageProtection,
} from './core/platform/storage-persistence';
import { SessionService } from './core/session/session.service';
import { SyncStatusChip } from './ui/sync-status-chip';

/** The app shell: header with the status chip and the routed screen. */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, SyncStatusChip],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  protected readonly session = inject(SessionService);
  protected readonly live = inject(LiveConnection);
  protected readonly storage = signal<StorageProtection>('unsupported');
  protected readonly now = signal(Date.now());

  constructor() {
    const tick = setInterval(() => this.now.set(Date.now()), 30_000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(tick);
      void this.live.stop();
    });
    void ensurePersistentStorage().then((s) => this.storage.set(s));

    let started = false;
    effect(() => {
      if (this.session.session() && !started) {
        started = true;
        void this.live.start(() => undefined);
      }
    });
  }
}
