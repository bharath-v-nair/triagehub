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
import { DEMO_BAR_PX, demoOn } from './core/demo/demo-mode';
import { LiveConnection } from './core/live/live-connection';
import { LockService } from './core/lock/lock.service';
import { DeviceReport } from './core/platform/device-report';
import { storageAtRisk } from './core/platform/storage-persistence';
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
import { DemoBar } from './features/demo/demo-bar';
import { DeviceCode } from './features/sign-in/device-code';
import { LockScreen } from './features/sign-in/lock-screen';
import { Icon } from './ui/icon';
import { TipButton } from './ui/tip-button';
import { LiveStatus } from './ui/live-status';

/**
 * The app shell (docs/design/DESIGN.md §Shell; app frame feedback, 10 Nov): a top bar with the product mark, the screen
 * title, the storage warning and live dot (words in tooltips), the clock and shift end, the person with their role and
 * device, and Lock; a left rail only for a role with several screens; the unsynced alarm; and the routed screen (hidden
 * while locked). S1 sign-in and the paired TVs draw their own full-screen layouts.
 */
@Component({
  selector: 'app-root',
  imports: [
    RouterOutlet,
    RouterLink,
    RouterLinkActive,
    DatePipe,
    LiveStatus,
    TipButton,
    DemoBar,
    DeviceCode,
    LockScreen,
    Icon,
  ],
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './app.html',
  styleUrl: './app.css',
})
export class App {
  protected readonly session = inject(SessionService);
  protected readonly sync = inject(SyncWorker);
  protected readonly live = inject(LiveConnection);
  protected readonly lock = inject(LockService);
  protected readonly demo = demoOn();
  readonly #report = inject(DeviceReport);
  protected readonly storage = this.#report.storage;
  protected readonly now = signal(Date.now());
  /** Only the roles that save clinical work on the device need to know their storage may be evicted (hazard H7). */
  protected readonly savesOffline = computed(() =>
    (this.session.session()?.roles ?? []).some((r) => ['DEO', 'Nurse', 'Doctor'].includes(r)),
  );
  /** Storage that may be evicted matters only while work is waiting to send (D3). */
  protected readonly storageWarning = computed(() =>
    storageAtRisk({
      storage: this.storage(),
      savesOffline: this.savesOffline(),
      // Conflicts are still only on this device too (review of D3).
      unsent: this.sync.pending() + this.sync.rejected() + this.sync.conflicts(),
    }),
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
  /** Navigation only when the role has more than one screen: a desk or a manager's single screen needs none. */
  protected readonly showRail = computed(
    () => !this.kiosk() && !this.signInPage() && !this.locked() && this.rail().length > 1,
  );
  /** "Red area tablet": which device this is, on clinical devices only. */
  readonly #device = computed(() => {
    const device = deviceLabel(this.session.session());
    return device === 'Laptop' ? '' : device;
  });
  /** "20:00": when the shift sign-in runs out. Shifts matter on clinical devices only; central laptops show none. */
  protected readonly shiftEnds = computed(() => {
    const s = this.session.session();
    if (!s?.staffId || this.locked() || !s.shiftExpiresAt || !this.#device()) return '';
    return new Date(s.shiftExpiresAt).toLocaleTimeString('en-GB', {
      hour: '2-digit',
      minute: '2-digit',
    });
  });
  /** The hosted demo's bar, on every screen but the start screen, which offers the same roles itself. */
  protected readonly demoBar = computed(() => this.demo && !this.#routeSignIn());
  protected readonly title = computed(() => (this.locked() ? 'Locked' : this.#routeTitle()));
  /** A TV route shows no patient data to a staff session, so it is never hidden behind the lock. */
  protected readonly locked = computed(() => this.lock.locked() && !this.kiosk());
  protected readonly person = computed(() => {
    const s = this.session.session();
    if (!s?.staffId || this.locked()) return null;
    const name = s.displayName ?? '';
    const sub = [roleLabel(s), this.#device()].filter(Boolean).join(' · ');
    const ends = this.shiftEnds();
    return {
      name,
      sub,
      initials: initials(name),
      /** "Asha R · Triage nurse · Triage tablet · shift ends 20:00": the name and tooltip, all of it on a tablet. */
      sentence: [name, sub, ends && `shift ends ${ends}`].filter(Boolean).join(' · '),
    };
  });
  /** The read-only snapshot tour (S22): no one signed in, not locked, and not the sign-in screen itself. */
  protected readonly tour = computed(
    () => this.session.mode() === 'tour' && !this.locked() && this.#routeTitle() !== 'Sign in',
  );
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

    // The sticky bars, the rail and the TVs start below the demo bar.
    effect(() =>
      document.documentElement.style.setProperty(
        '--demo-h',
        `${this.demoBar() ? DEMO_BAR_PX : 0}px`,
      ),
    );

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
      // A wall-board TV starts its own hub once it has read its board, so the shell must not open a second one.
      const owner = s?.staffId || (s && s.deviceKind !== 'wall_board' ? 'device' : null);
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
