import { DOCUMENT } from '@angular/common';
import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { Router } from '@angular/router';
import { LiveConnection } from '../../core/live/live-connection';
import { SessionService } from '../../core/session/session.service';
import { DemoInfoService, demoStartFor } from '../../core/session/demo-info';
import { TvPairing } from '../tv-pairing/tv-pairing';
import { isStale, pageOf, panels } from './display';
import { DisplayFeed } from './display-feed';

const TICK_MS = 1_000;
const PAGE_MS = 15_000;
const POLL_MS = 10_000;
const REHUB_MS = 60_000;
/** Burn-in guard (N28): the whole layout moves a little every 5 minutes; panel order never changes. */
const DRIFT_MS = 5 * 60_000;
/** Offsets inside the page margin (x vw, y vh), so every edge keeps some space. */
const DRIFTS = [
  [0, 0],
  [1.4, 0.6],
  [-1.4, -0.6],
];
/** 2 columns × 3 rows per panel (readable at 5–10 m); the "with doctor" line holds 5 at 16:9. */
const PER_PANEL = 6;
const PER_LINE = 5;

const hhmm = (t: number) =>
  new Date(t).toLocaleTimeString('en-IN', { hour: '2-digit', minute: '2-digit', hour12: false });

/**
 * S6 waiting-room display (ADR 0016, LLD §4.7). Read-only, on a paired TV with a device credential only: tokens, never
 * names. "Now calling" on top, then Waiting for a nurse, Yellow and Green waiting, and one neutral "with doctor" line;
 * Red has no list. Live through the hub, caught up by version after a reconnect; when it is not live the clock goes,
 * tokens dim and the banner says staff will call in person, so an old list never passes for a current one.
 */
@Component({
  selector: 'th-display-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TvPairing],
  templateUrl: './display-screen.html',
  styleUrl: './display-screen.css',
  host: {
    'data-theme': 'dark',
    'data-density': 'display',
    '[style.--dx]': 'drift()[0] + "vw"',
    '[style.--dy]': 'drift()[1] + "vh"',
  },
})
export class DisplayScreen {
  protected readonly feed = new DisplayFeed(inject(HttpClient));
  protected readonly live = inject(LiveConnection);
  readonly #session = inject(SessionService);
  readonly #demoInfo = inject(DemoInfoService);
  readonly #router = inject(Router);
  readonly #document = inject(DOCUMENT);
  /** Not paired, and not a demo stack, where the start page pairs the screens. */
  readonly #mayPair = signal(false);
  protected readonly demo = computed(() => !!this.#session.session()?.demo);
  protected readonly now = signal(Date.now());

  protected readonly lists = computed(() => panels(this.feed.board()));
  protected readonly stale = computed(() =>
    isStale({
      feed: this.feed.state(),
      live: this.live.state(),
      lastGoodAt: this.feed.lastGoodAt(),
      now: this.now(),
    }),
  );
  /** What fills the screen: the board once a list has loaded (dimmed when stale), else a full-screen message. */
  protected readonly view = computed(() => {
    const s = this.feed.state();
    if (s === 'denied') return 'denied';
    if (s === 'unpaired') return this.#mayPair() ? 'pairing' : 'loading';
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
  /** Pages count from when the screen opened, so the first page always shows first. */
  readonly #openedAt = Date.now();
  readonly #pageTick = computed(() => Math.floor((this.now() - this.#openedAt) / PAGE_MS));
  protected readonly queues = computed(() => {
    const l = this.lists();
    const tick = this.#pageTick();
    return [
      {
        id: 'triage',
        en: 'Waiting to see a nurse',
        ml: 'നഴ്സിനെ കാണാൻ',
        ...pageOf(l.triage, PER_PANEL, tick),
      },
      {
        id: 'yellow',
        en: 'Yellow waiting',
        ml: 'മഞ്ഞ · കാത്തിരിപ്പ്',
        ...pageOf(l.yellow, PER_PANEL, tick),
      },
      {
        id: 'green',
        en: 'Green waiting',
        ml: 'പച്ച · കാത്തിരിപ്പ്',
        ...pageOf(l.green, PER_PANEL, tick),
      },
    ];
  });
  protected readonly withDoctor = computed(() =>
    pageOf(this.lists().withDoctor, PER_LINE, this.#pageTick()),
  );

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), TICK_MS);
    const unlisten = this.live.listen((name, payload) => {
      if (name === 'displayChanged') this.feed.push(payload);
    });
    // Leaving live: check at once (a failure shows "not live" now); back to live: catch up. Every 10 s while not live,
    // or while the last read failed, try again.
    let first = true;
    let wasLive = false;
    effect(() => {
      const isLive = this.live.state() === 'live';
      untracked(() => {
        if (!first && isLive !== wasLive) void this.feed.catchUp();
        first = false;
        wasLive = isLive;
      });
    });
    effect(() => {
      if (this.feed.state() === 'unpaired') untracked(() => void this.#unpaired());
    });
    const poll = setInterval(() => {
      if (this.view() === 'pairing') return;
      if (this.live.state() !== 'live' || this.feed.state() !== 'ok') void this.feed.catchUp();
    }, POLL_MS);
    // After its automatic retries the hub gives up and the screen polls every 10 s; a TV runs all day, so try again.
    const rehub = setInterval(() => {
      if (this.live.state() === 'polling') void this.live.start(() => undefined);
      // The check after pairing got no answer: without a session the app shell never starts the live connection.
      if (this.feed.state() === 'ok' && !this.#session.session()) void this.#session.refresh();
    }, REHUB_MS);
    destroy.onDestroy(() => {
      clearInterval(tick);
      clearInterval(poll);
      clearInterval(rehub);
      unlisten();
    });
    void this.feed.load();
  }

  /** Paired: the session names this TV, which starts the live connection (app shell), and the tokens load. */
  protected async start(): Promise<void> {
    await this.#session.refresh();
    // Removed and paired again: the shell sees the same kind of device and does not connect again by itself.
    if (this.live.state() === 'polling') void this.live.start(() => undefined);
    await this.feed.load();
  }

  async #unpaired(): Promise<void> {
    const start = demoStartFor(this.#router.url, null, await this.#demoInfo.load());
    if (start) this.#document.location.replace(start);
    else this.#mayPair.set(true);
  }

  /** 1..n, for the page dots beside "1/2"; past 5 pages the numbers alone say it (the dots would not fit). */
  protected dots(pages: number): number[] {
    return pages > 5 ? [] : Array.from({ length: pages }, (_, i) => i + 1);
  }

  protected pre(token: string): string {
    const i = token.indexOf('-');
    return i < 0 ? '' : token.slice(0, i + 1);
  }

  protected num(token: string): string {
    return token.slice(token.indexOf('-') + 1);
  }
}
