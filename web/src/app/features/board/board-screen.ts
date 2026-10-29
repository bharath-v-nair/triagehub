import { HttpClient } from '@angular/common/http';
import { TitleCasePipe } from '@angular/common';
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
import { RouterLink } from '@angular/router';
import { LiveConnection } from '../../core/live/live-connection';
import { LiveDb } from '../../core/store/live-db';
import {
  type BoardRow,
  KNOWN_ZONES,
  type ZoneFilter,
  attention,
  boardRows,
  inZone,
  sortBoard,
} from './board';
import { BoardFeed } from './board-feed';
import { TIMER_TEXT, alertText, waitText } from './labels';

const FILTER_KEY = 'boardZoneFilter';
const TICK_MS = 15_000;

/**
 * S5 zone board (doctor workstation). The server's open arrivals with timers worked out here from server times, and a
 * "Needs attention" band (Red not seen, overdue re-triage, triage alerts) that no filter ever hides. Live through the
 * hub; catches up from the change feed after a reconnect (LLD §3).
 */
@Component({
  selector: 'th-board-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, TitleCasePipe],
  templateUrl: './board-screen.html',
  styleUrl: './board-screen.css',
})
export class BoardScreen {
  readonly #db = inject(LiveDb);
  protected readonly feed = new BoardFeed(inject(HttpClient), this.#db);
  protected readonly live = inject(LiveConnection);
  protected readonly now = signal(Date.now());
  protected readonly filter = signal<ZoneFilter>('all');
  protected readonly timerText = TIMER_TEXT;
  protected readonly waitText = waitText;
  protected readonly filters: { id: ZoneFilter; label: string }[] = [
    { id: 'all', label: 'All' },
    { id: 'none', label: 'Not triaged' },
    { id: 'red', label: 'Red' },
    { id: 'yellow', label: 'Yellow' },
    { id: 'green', label: 'Green' },
  ];

  protected readonly rows = computed(() =>
    boardRows(this.feed.items(), this.feed.due(), this.feed.alertIds(), this.now()),
  );
  protected readonly urgent = computed(() => attention(this.rows()));
  protected readonly alertText = alertText;
  protected readonly shown = computed(() => sortBoard(inZone(this.rows(), this.filter())));
  /** Urgent patients the zone filter leaves out of the grid (they stay in the band above it). */
  protected readonly urgentElsewhere = computed(() => {
    const shown = new Set(this.shown().map((r) => r.arrivalId));
    return this.urgent().filter((r) => !shown.has(r.arrivalId)).length;
  });
  protected readonly counts = computed(() => {
    const c: Record<ZoneFilter, number> = { all: 0, none: 0, red: 0, yellow: 0, green: 0 };
    for (const r of this.rows()) {
      c.all++;
      const z = (r.zone ?? 'none') as ZoneFilter;
      if (z in c) c[z]++;
    }
    return c;
  });

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), TICK_MS);
    const unlisten = this.live.listen((name, payload) => {
      if (name === 'change') void this.feed.apply([payload]);
    });
    // After a reconnect, or every 10 s while the hub is down, catch up from the feed by version.
    let wasLive = true;
    let poll: ReturnType<typeof setInterval> | undefined;
    effect(() => {
      const state = this.live.state();
      untracked(() => {
        if (state === 'live' && !wasLive) void this.feed.catchUp();
        wasLive = state === 'live';
        clearInterval(poll);
        if (state === 'polling') poll = setInterval(() => void this.feed.catchUp(), 10_000);
      });
    });
    destroy.onDestroy(() => {
      clearInterval(tick);
      clearInterval(poll);
      unlisten();
      this.feed.stop();
    });
    void this.#db.getMeta<ZoneFilter>(FILTER_KEY).then((f) => f && this.filter.set(f));
    void this.feed.start();
  }

  protected setFilter(f: ZoneFilter): void {
    this.filter.set(f);
    void this.#db.setMeta(FILTER_KEY, f);
  }

  protected why(r: BoardRow): string {
    const out: string[] = [];
    if (r.alert) out.push(alertText(this.feed.alerts().get(r.arrivalId)?.reasons ?? []));
    if (r.zone === 'red' && r.stage !== 'seen') out.push('Red, not seen by a doctor');
    if (r.timer === 'critical' || r.timer === 'overdue')
      out.push(`Re-triage ${TIMER_TEXT[r.timer].toLowerCase()}`);
    if (r.zone && !KNOWN_ZONES.includes(r.zone)) out.push('Unknown zone: check now');
    return out.join(' · ');
  }

  protected dueText(r: BoardRow): string {
    if (!r.dueAt) return '';
    const min = Math.round((Date.parse(r.dueAt) - this.now()) / 60_000);
    return min >= 0 ? ` · in ${min} min` : ` · ${-min} min late`;
  }

  protected dataAge(): string {
    const at = this.feed.fetchedAt();
    if (!at) return 'never loaded on this workstation';
    const min = Math.floor((this.now() - at) / 60_000);
    return min < 1 ? 'less than a minute ago' : `${min} min ago`;
  }
}
