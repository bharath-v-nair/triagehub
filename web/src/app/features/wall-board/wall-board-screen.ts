import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  type ElementRef,
  afterRenderEffect,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { LiveConnection } from '../../core/live/live-connection';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { type GroupZone, hasAlert, zoneGroups } from '../board/board';
import { WaitCell } from '../board/wait-cell';
import { isStale } from '../display/display';
import {
  fitWall,
  moreNote,
  needGroups,
  rowBudget,
  stuckLine,
  deceasedWallLine,
  tileStatus,
  wallLayout,
  wallNeeds,
  wallRows,
  wallSplit,
} from './wall-board';
import { WallBoardFeed } from './wall-board-feed';
import { WallPairing, spaced } from './wall-pairing';

const TICK_MS = 1_000;
/** Waits and re-triage states move with time; a read every 30 s keeps the server's timer states in step. */
const REFRESH_MS = 30_000;
/** While not live, or after a failed read: try every 10 s, as the waiting-room display. */
const RETRY_MS = 10_000;
const PAIR_POLL_MS = 3_000;
const REHUB_MS = 60_000;
/** Laid out for a 1920×1080 TV and scaled to the screen, so a 720p set shows the same board. */
const DESIGN_W = 1920;
const DESIGN_H = 1080;
/** Burn-in guard (N28): the board moves a little every 5 minutes; the order never changes. */
const DRIFT_MS = 5 * 60_000;
const DRIFTS = [
  [0, 0],
  [10, 6],
  [-10, -6],
];
const GROUP_LABEL: Record<GroupZone, string> = {
  none: 'Not triaged',
  red: 'Red',
  yellow: 'Yellow',
  green: 'Green',
};

const hhmm = (t: number) =>
  new Date(t).toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit', hour12: false });

/**
 * The staff wall board (ADR 0019 §10): a read-only TV at the nurses' station, read across the room. Tokens only, never a
 * patient's name or complaint: "Needs doctor now", then every zone with its tokens, wait against target, re-triage due and
 * "With". Paired and locked like the waiting-room display (no staff sign-in, no menu); when it is not live the board greys
 * out and says so, so an old board never passes for a current one.
 */
@Component({
  selector: 'th-wall-board-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip, WaitCell],
  templateUrl: './wall-board-screen.html',
  styleUrl: './wall-board-screen.css',
  host: {
    class: 'dark',
    'data-theme': 'dark',
    'data-density': 'display',
    '[style.--dx.px]': 'drift()[0]',
    '[style.--dy.px]': 'drift()[1]',
    '[style.zoom]': 'scale()',
  },
})
export class WallBoardScreen {
  readonly #http = inject(HttpClient);
  protected readonly feed = new WallBoardFeed(this.#http);
  protected readonly pairing = new WallPairing(this.#http);
  protected readonly live = inject(LiveConnection);
  readonly #session = inject(SessionService);
  protected readonly now = signal(Date.now());
  protected readonly scale = signal(1);

  /** Arrivals open over 24 h (not Red) are set aside: one line counts them; every count and tile below is the rest (ADR 0024). */
  readonly #split = computed(() => wallSplit(wallRows(this.feed.items(), this.now())));
  protected readonly rows = computed(() => this.#split().current);
  protected readonly stuck = computed(() => this.#split().stuck);
  protected readonly deceased = computed(() => this.#split().deceased);
  protected readonly deceasedWallLine = deceasedWallLine;
  protected readonly stuckLine = stuckLine;
  protected readonly needs = computed(() => wallNeeds(this.rows()));
  protected readonly needGroups = computed(() => needGroups(this.needs()));
  protected readonly layout = computed(() => wallLayout(this.rows().length));
  /** Rows of tiles the screen holds, measured after a render that overflowed; unlimited until then. */
  readonly #budget = signal(Infinity);
  protected readonly wallEl = viewChild<ElementRef<HTMLElement>>('wall');
  readonly #fit = computed(() => {
    const { cols } = this.layout();
    const all = zoneGroups(this.rows());
    const need = all.map((g) => ({
      zone: g.zone,
      rows: Math.ceil(g.rows.length / cols),
      // Tiles that need action, plus the "+N more" tile, are never cut.
      keep: Math.ceil((g.rows.filter(hasAlert).length + 1) / cols),
    }));
    return { all, rows: rowBudget(need, this.#budget()) };
  });
  /**
   * Red and the tiles that need action alone overflow the screen: what falls off the bottom would be hidden with no "+N more",
   * so the wall says so (fail safe) instead of passing as complete.
   */
  protected readonly overfull = computed(
    () => this.#fit().rows.reduce((a, b) => a + b, 0) > this.#budget(),
  );
  /** Patients who need action but sit behind a "+N more" tile because even their tiles do not fit (D1): the wall says so. */
  protected readonly hiddenAction = computed(() =>
    this.groups().reduce((n, g) => n + g.more.action, 0),
  );
  protected readonly groups = computed(() => {
    const { cols } = this.layout();
    const { all, rows } = this.#fit();
    return all.map((g, i) => {
      // Red is never capped: every Red patient stays on the wall.
      const fit =
        g.zone === 'red' ? { shown: g.rows, hidden: [] } : fitWall(g.rows, rows[i]! * cols);
      return { ...g, label: GROUP_LABEL[g.zone], ...fit, more: moreNote(fit.hidden) };
    });
  });
  /** Changes when the screen's shape may: then the budget is measured again from "everything shown". */
  readonly #shape = computed(
    () =>
      `${this.layout().cols}|${this.needs().length}|${zoneGroups(this.rows())
        .map((g) => g.rows.length)
        .join(',')}`,
  );
  protected readonly stale = computed(() =>
    isStale({
      feed: this.feed.state() === 'ok' ? 'ok' : 'error',
      live: this.live.state(),
      lastGoodAt: this.feed.lastGoodAt(),
      now: this.now(),
    }),
  );
  /** A staff session on this browser: the app shell already runs the hub for it. */
  protected readonly workstation = computed(() => !!this.#session.session()?.staffId);
  /**
   * What fills the screen: the board once read (greyed when stale), the pairing code when the server says this browser is no
   * device (401), "not a wall board" for any other device (403: a workstation is never paired from here), else a message.
   */
  protected readonly view = computed(() => {
    const s = this.feed.state();
    if (s === 'forbidden') return 'workstation';
    if (s === 'unpaired') return 'pairing';
    if (this.feed.lastGoodAt() !== null) return 'board';
    return s === 'loading' ? 'loading' : 'error';
  });
  protected readonly clock = computed(() => hhmm(this.now()));
  protected readonly since = computed(() => {
    const at = this.feed.lastGoodAt();
    return at === null ? '' : hhmm(at);
  });
  protected readonly drift = computed(
    () => DRIFTS[Math.floor(this.now() / DRIFT_MS) % DRIFTS.length],
  );
  protected readonly code = computed(() => spaced(this.pairing.code() ?? ''));
  protected readonly zoneWord = zoneWord;
  /**
   * The enter class for a new tile (DESIGN.md §Motion: slide in 8 px, a 2 s petrol ring): empty until the first board has
   * been drawn, so opening the screen never animates every tile.
   */
  protected readonly arrive = signal('');
  #arriveSoon: ReturnType<typeof setTimeout> | undefined;
  /**
   * One grow pass per department shape, spent only when a row of the tallest tiles fits: freed room (after a cut, a late web
   * font, a shorter "Needs doctor now") fills again without first drawing every tile, and cut → grow can never loop.
   */
  #grows = 0;
  protected readonly tileStatus = tileStatus;

  constructor() {
    const destroy = inject(DestroyRef);
    // A TV cannot scroll: after a render that overflows, take off as many tile rows as the measured overflow needs (usually one
    // pass), from the biggest quiet group first (rowBudget). A new shape keeps the budget and may grow it once by the free
    // rows measured above the legend, so it settles (one grow, then cuts only) and never flashes an overflowing frame.
    effect(() => {
      this.#shape();
      this.#grows = 1;
    });
    afterRenderEffect(() => {
      const groups = this.groups();
      const cols = this.layout().cols;
      const wall = this.wallEl()?.nativeElement;
      const tile = wall?.querySelector<HTMLElement>('.wall-item');
      if (!wall || !tile) return;
      // Turned on a moment after the first board is drawn: the enter binding is read after this render, so setting it now
      // would animate every tile of the first board.
      if (!this.#arriveSoon)
        this.#arriveSoon = setTimeout(() => this.arrive.set('wall-arrive'), 500);
      const over = wall.scrollHeight - wall.clientHeight;
      const gap = parseFloat(getComputedStyle(tile.parentElement!).rowGap) || 0;
      // The tallest tile on screen (tiles with two status pills are about twice a quiet one): a quiet first tile under-counts
      // the overflow and cut the wall to no rows at all (D1). Erring tall cuts a row too many at worst; the grow pass refills it.
      const tallest = Math.max(
        ...[...wall.querySelectorAll<HTMLElement>('.wall-item')].map((e) => e.offsetHeight),
      );
      const rowH = tallest + gap;
      const shown = groups.reduce(
        (n, g) => n + Math.ceil((g.shown.length + (g.hidden.length ? 1 : 0)) / cols),
        0,
      );
      if (over > 1) {
        untracked(() => this.#budget.set(Math.max(0, shown - Math.ceil(over / rowH))));
        return;
      }
      // Room freed (fewer patients, a shorter "Needs doctor now"): bring hidden tiles back by the rows that now fit. Never a
      // reset to "everything", which would draw an overflowing frame and cut it again (a visible flicker on the TV).
      const legend = wall.querySelector<HTMLElement>('.wall-legend');
      const last = legend?.previousElementSibling as HTMLElement | null;
      const free =
        legend && last
          ? legend.offsetTop -
            (last.offsetTop + last.offsetHeight) -
            (parseFloat(getComputedStyle(wall).rowGap) || 0)
          : 0;
      const hidden = groups.some((g) => g.hidden.length > 0);
      if (this.#grows > 0 && hidden && free >= rowH) {
        this.#grows--;
        untracked(() => this.#budget.set(shown + Math.floor(free / rowH)));
      }
    });
    const fit = () =>
      this.scale.set(Math.min(window.innerWidth / DESIGN_W, window.innerHeight / DESIGN_H));
    fit();
    window.addEventListener('resize', fit);
    const tick = setInterval(() => this.now.set(Date.now()), TICK_MS);
    const unlisten = this.live.listen((name, payload) => {
      if (name === 'wallChanged') this.feed.nudge(payload);
    });

    // The hub starts once this TV has read its board (the app shell starts it only for a staff session).
    let hubStarted = false;
    effect(() => {
      if (this.feed.state() !== 'ok' || this.workstation()) return;
      untracked(() => {
        if (hubStarted) return;
        hubStarted = true;
        void this.live.start(() => undefined);
      });
    });
    // Back to live: read again at once (nudges may have been missed while away).
    let wasLive = false;
    effect(() => {
      const isLive = this.live.state() === 'live';
      untracked(() => {
        if (isLive && !wasLive && hubStarted) void this.feed.load();
        wasLive = isLive;
      });
    });
    // Unpaired: show a new code each time the screen becomes unpaired (first start, or a revoked device), then wait for an
    // admin to type it.
    let wasPairing = false;
    effect(() => {
      const pairing = this.view() === 'pairing';
      untracked(() => {
        if (pairing && !wasPairing) void this.pairing.start();
        wasPairing = pairing;
      });
    });
    let polling = false;

    let lastRead = Date.now();
    const timer = setInterval(() => {
      const view = this.view();
      if (view === 'pairing') {
        // One poll at a time, so a slow poll and an expiry never start two pairings (the code would change while typed).
        if (this.pairing.state() === 'waiting' && !polling) {
          polling = true;
          void this.pairing
            .poll()
            .then((paired) => {
              if (paired) void this.feed.load();
            })
            .finally(() => (polling = false));
        }
        return;
      }
      if (view === 'workstation') return;
      const behind = this.live.state() !== 'live' || this.feed.state() !== 'ok';
      if (Date.now() - lastRead >= (behind ? RETRY_MS : REFRESH_MS)) {
        lastRead = Date.now();
        void this.feed.load();
      }
    }, PAIR_POLL_MS);
    const rehub = setInterval(() => {
      if (hubStarted && this.live.state() === 'polling') void this.live.start(() => undefined);
    }, REHUB_MS);
    destroy.onDestroy(() => {
      window.removeEventListener('resize', fit);
      clearInterval(tick);
      clearInterval(timer);
      clearInterval(rehub);
      clearTimeout(this.#arriveSoon);
      unlisten();
    });
    void this.feed.load();
  }
}
