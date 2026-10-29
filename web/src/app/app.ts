import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  effect,
  inject,
  signal,
} from '@angular/core';
import { Router, RouterOutlet } from '@angular/router';
import { LiveConnection } from './core/live/live-connection';
import { LockService } from './core/lock/lock.service';
import {
  ensurePersistentStorage,
  type StorageProtection,
} from './core/platform/storage-persistence';
import { rerouteFor } from './core/session/roles';
import { SessionService } from './core/session/session.service';
import { SyncWorker } from './core/sync/sync-worker';
import { LockScreen } from './features/sign-in/lock-screen';
import { SyncStatusChip } from './ui/sync-status-chip';

/** The app shell: header with the status chip and Lock, the unsynced alarm, and the routed screen (hidden while locked). */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, SyncStatusChip, LockScreen],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  protected readonly session = inject(SessionService);
  protected readonly sync = inject(SyncWorker);
  protected readonly live = inject(LiveConnection);
  protected readonly lock = inject(LockService);
  protected readonly storage = signal<StorageProtection>('unsupported');
  protected readonly now = signal(Date.now());

  constructor() {
    const tick = setInterval(() => this.now.set(Date.now()), 30_000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(tick);
      this.lock.stop();
      this.sync.stop();
      void this.live.stop();
    });
    void ensurePersistentStorage().then((s) => this.storage.set(s));

    // A different person on this device (sign-in or resume): leave a screen that is not theirs.
    const router = inject(Router);
    let person: string | null = null;
    let started = false;
    effect(() => {
      const s = this.session.session();
      const id = s?.staffId ?? null;
      if (id && person && id !== person) {
        const target = rerouteFor(router.url, s);
        if (target) void router.navigateByUrl(target);
      }
      if (id) person = id;
      if (s?.staffId) this.lock.start(s.idleHideSeconds ?? 120);
      else this.lock.stop();
      if (s && !started) {
        started = true;
        void this.live.start(() => undefined);
      }
    });
  }
}
