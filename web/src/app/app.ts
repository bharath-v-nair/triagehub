import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { DatePipe } from '@angular/common';
import { toSignal } from '@angular/core/rxjs-interop';
import { NavigationEnd, Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { filter, map } from 'rxjs';
import { LiveConnection } from './core/live/live-connection';
import { LockService } from './core/lock/lock.service';
import { DeviceReport } from './core/platform/device-report';
import {
  RAIL,
  ROUTE_ROLES,
  deviceLabel,
  hasAnyRole,
  initials,
  rerouteFor,
  roleLabel,
} from './core/session/roles';
import { SessionService } from './core/session/session.service';
import { SyncWorker } from './core/sync/sync-worker';
import { LockScreen } from './features/sign-in/lock-screen';
import { Icon } from './ui/icon';
import { SyncStatusChip } from './ui/sync-status-chip';

/**
 * The app shell (docs/design/DESIGN.md §Shell): a left rail with the role's own screens and Lock; a top bar with the
 * screen title, device and shift, status chip, clock and the person; the unsynced alarm; and the routed screen (hidden
 * while locked). S1 sign-in and the paired TVs draw their own full-screen layouts.
 */
@Component({
  selector: 'app-root',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, DatePipe, SyncStatusChip, LockScreen, Icon],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  protected readonly session = inject(SessionService);
  protected readonly sync = inject(SyncWorker);
  protected readonly live = inject(LiveConnection);
  protected readonly lock = inject(LockService);
  readonly #report = inject(DeviceReport);
  protected readonly storage = this.#report.storage;
  protected readonly now = signal(Date.now());
  /** Only the roles that save clinical work on the device need to know their storage may be evicted (hazard H7). */
  protected readonly savesOffline = computed(() =>
    (this.session.session()?.roles ?? []).some((r) => ['DEO', 'Nurse', 'Doctor'].includes(r)),
  );
  readonly #router = inject(Router);
  /** The routed screen's title (app.routes.ts), read after each navigation. */
  readonly #routeTitle = toSignal(
    this.#router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map(() => {
        let r = this.#router.routerState.snapshot.root;
        while (r.firstChild) r = r.firstChild;
        return r.title ?? '';
      }),
    ),
    { initialValue: '' },
  );
  /** A screen with no staff chrome: a paired TV (S6 display, staff wall board). */
  readonly #routeKiosk = toSignal(
    this.#router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map(() => {
        let r = this.#router.routerState.snapshot.root;
        while (r.firstChild) r = r.firstChild;
        return r.data['kiosk'] === true;
      }),
    ),
    { initialValue: false },
  );
  protected readonly kiosk = computed(
    () => this.#routeKiosk() || this.session.session()?.deviceKind === 'display',
  );
  /** S1 draws its own split layout (product panel and form) with its own landmarks (route data `signIn`). */
  readonly #routeSignIn = toSignal(
    this.#router.events.pipe(
      filter((e) => e instanceof NavigationEnd),
      map(() => {
        let r = this.#router.routerState.snapshot.root;
        while (r.firstChild) r = r.firstChild;
        return r.data['signIn'] === true;
      }),
    ),
    { initialValue: false },
  );
  protected readonly signInPage = computed(() => this.#routeSignIn() && !this.locked());
  /** The role's own screens (ADR 0019 §6); empty when nobody is signed in. */
  protected readonly rail = computed(() => {
    const s = this.session.session();
    return RAIL.filter((r) => hasAnyRole(s, ROUTE_ROLES[r.path]));
  });
  /** "Triage tablet · shift ends 20:00": which device this is and when the shift sign-in runs out. */
  protected readonly context = computed(() => {
    const s = this.session.session();
    if (!s?.staffId || this.locked()) return '';
    const ends = s.shiftExpiresAt
      ? new Date(s.shiftExpiresAt).toLocaleTimeString('en-GB', {
          hour: '2-digit',
          minute: '2-digit',
        })
      : '';
    // Shifts matter on clinical devices only; central laptops show neither line.
    const device = deviceLabel(s);
    if (!device || device === 'Laptop') return '';
    return [device, ends && `shift ends ${ends}`].filter(Boolean).join(' · ');
  });
  protected readonly title = computed(() => (this.locked() ? 'Locked' : this.#routeTitle()));
  /** A TV route shows no patient data to a staff session, so it is never hidden behind the lock. */
  protected readonly locked = computed(() => this.lock.locked() && !this.kiosk());
  protected readonly person = computed(() => {
    const s = this.session.session();
    return s?.staffId && !this.locked()
      ? { name: s.displayName ?? '', role: roleLabel(s), initials: initials(s.displayName ?? '') }
      : null;
  });
  /** The read-only snapshot tour (S22): no one signed in, not locked, and not the sign-in screen itself. */
  protected readonly tour = computed(
    () => this.session.mode() === 'tour' && !this.locked() && this.#routeTitle() !== 'Sign in',
  );
  /** Tablets use the comfortable density: a taller header and bigger lock button (mockup topBar). */
  protected readonly comfortable = computed(() => this.session.session()?.deviceKind === 'tablet');
  protected readonly clock = computed(() =>
    new Date(this.now()).toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' }),
  );

  constructor() {
    const tick = setInterval(() => this.now.set(Date.now()), 15_000);
    inject(DestroyRef).onDestroy(() => {
      clearInterval(tick);
      this.lock.stop();
      this.sync.stop();
      void this.live.stop();
    });
    // Storage protection and the heartbeat that keeps the ops view's "last seen" and unsent count true (S7, N33).
    this.#report.start();

    // Density tokens by device (design tokens, mockup manifest): tablet comfortable, display its own, desks compact.
    effect(() => {
      const kind = this.session.session()?.deviceKind;
      document.documentElement.dataset['density'] =
        kind === 'tablet' ? 'comfortable' : kind === 'display' ? 'display' : 'compact';
    });

    // A different person on this device (sign-in or resume): leave a screen that is not theirs.
    const router = this.#router;
    let person: string | null = null;
    // Whose hub connection is open: the server ties it to one session and closes it when another person signs in.
    let liveFor: string | null = null;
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
      const owner = s ? s.staffId || 'device' : null;
      if (owner && owner !== liveFor) {
        const restart = liveFor !== null;
        liveFor = owner;
        void (restart ? this.live.stop() : Promise.resolve()).then(() =>
          this.live.start(() => undefined),
        );
      }
    });
  }
}
