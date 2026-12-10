import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
  viewChildren,
} from '@angular/core';
import { Router, RouterLink } from '@angular/router';
import { LiveConnection } from '../../core/live/live-connection';
import { BoardMarkLeft } from './board-mark-left';
import { SessionService } from '../../core/session/session.service';
import { LiveDb } from '../../core/store/live-db';
import { Icon, type IconName } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import {
  type BoardRow,
  GROUPS,
  actNow,
  type GroupZone,
  type ZoneFilter,
  boardRows,
  fitColumn,
  groupOf,
  hasAlert,
  inGroup,
  initials,
  needs,
  rowStatus,
  shortDoctor,
  deceasedLine,
  mlcBadge,
  openLong,
  splitStuck,
  tokenText,
  triagedByChip,
  zoneGroups,
} from './board';
import { duration } from './duration';
import { BoardFeed } from './board-feed';
import { DoctorNames } from './doctor-names';
import { alertText, needText, sexAge } from './labels';
import { WaitCell } from './wait-cell';
import { label } from '../../core/labels';
import { PopoverButton } from '../kit/popover';
import { StatusChip, type StatusItem } from '../kit/status-chip';
import { TipButton } from '../../ui/tip-button';

type Layout = 'table' | 'columns';
const FILTER_KEY = 'boardZoneFilter';
/** Per doctor on this workstation (ADR 0019 §2): another doctor signing in here starts on the default D table. */
const layoutKey = (staffId: string | null) => `boardLayout:${staffId ?? 'nobody'}`;
const TICK_MS = 15_000;
/** Card height + gap when no card has been measured yet. */
const CARD_PX = 62;
const GAP_PX = 6;

const SHAPE: Record<string, IconName> = { red: 'triangle', yellow: 'circle', green: 'square' };

/**
 * S5 zone board (doctor workstation) in direction D (ADR 0019 §2–3): "Needs doctor now" pinned on top, then one table
 * grouped by zone with sticky group headers (count, target, over target), or, per doctor, E: zone columns of cards.
 * Both views use one sort, flag and wait function (`board.ts`). Live through the hub; catches up from the change feed
 * after a reconnect (LLD §3).
 */
@Component({
  selector: 'th-board-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    Icon,
    ZoneChip,
    WaitCell,
    StatusChip,
    PopoverButton,
    TipButton,
    BoardMarkLeft,
  ],
  templateUrl: './board-screen.html',
  styleUrl: './board-screen.css',
})
export class BoardScreen {
  readonly #db = inject(LiveDb);
  readonly #router = inject(Router);
  readonly #session = inject(SessionService);
  protected readonly doctors = inject(DoctorNames);
  protected readonly feed = new BoardFeed(inject(HttpClient), this.#db);
  protected readonly live = inject(LiveConnection);
  protected readonly now = signal(Date.now());
  protected readonly filter = signal<ZoneFilter>('all');
  protected readonly layout = signal<Layout>('table');
  protected readonly query = signal('');
  /** Columns the doctor opened past "+N more". */
  protected readonly expanded = signal<ReadonlySet<GroupZone>>(new Set());
  /** Cards each column has room for (measured; everyone until then). */
  protected readonly capacity = signal<Partial<Record<GroupZone, number>>>({});

  protected readonly groupOf = groupOf;
  protected readonly zoneWord = zoneWord;
  protected readonly sexAge = sexAge;
  protected readonly needText = needText;
  protected readonly alertText = alertText;
  protected readonly shape = (z: string | null) => (z ? SHAPE[z] : undefined);
  protected readonly filters: { id: ZoneFilter; label: string }[] = [
    { id: 'all', label: 'All' },
    { id: 'none', label: 'Not triaged' },
    { id: 'red', label: 'Red' },
    { id: 'yellow', label: 'Yellow' },
    { id: 'green', label: 'Green' },
  ];

  readonly #split = computed(() =>
    splitStuck(boardRows(this.feed.items(), this.feed.due(), this.feed.alerts(), this.now())),
  );
  /** The board's rows: arrivals open over 24 h (never a Red) are set aside in their own group at the bottom (ADR 0024 §1). */
  protected readonly rows = computed(() => this.#split().current);
  /** "Open over 24 h: check if still here", oldest first. */
  protected readonly stuckRows = computed(() => this.#split().stuck);
  /** The set-aside rows the search matches (all of them with no search); a match opens the group (ADR 0024 §1). */
  protected readonly stuckShown = computed(() => {
    const q = this.query().trim().toLowerCase();
    return q ? this.stuckRows().filter((r) => matches(r, q)) : this.stuckRows();
  });
  /** "Deceased · body in the ED" (ADR 0027 §8): its own group at the bottom, no timer, no alerts, until Left ED. */
  protected readonly deceasedRows = computed(() => this.#split().deceased);
  protected readonly deceasedLine = deceasedLine;
  protected readonly mlcBadge = mlcBadge;
  /** "Died in ED · 25 min ago": the decision's words and how long since it was recorded. */
  protected readonly deathText = (r: BoardRow) => {
    const at = Date.parse(r.decision?.at ?? '');
    const word = r.decision?.word ?? 'Death recorded';
    return Number.isNaN(at)
      ? word
      : `${word} · ${duration(Math.max(0, Math.floor((this.now() - at) / 60_000)))} ago`;
  };
  protected readonly openLong = openLong;
  protected readonly duration = duration;
  protected readonly needs = computed(() => needs(this.rows()));
  /** Each row's status chip items, most urgent first, and the rows that need action now (their chip pulses). */
  protected readonly status = computed(
    () => new Map(this.rows().map((r) => [r.arrivalId, rowStatus(r, this.now())])),
  );
  protected readonly act = computed(() => {
    const st = this.status();
    return new Set(
      this.rows()
        .filter((r) => actNow(r, st.get(r.arrivalId) ?? []))
        .map((r) => r.arrivalId),
    );
  });
  /** The ⓘ Key's sample chips (no patient data). */
  protected readonly keyChips: Record<'critical' | 'late' | 'soon' | 'note', StatusItem[]> = {
    critical: [
      { tone: 'critical', icon: 'timer', short: '12 min over', full: 'Critical: act now.' },
    ],
    late: [
      { tone: 'late', icon: 'alert', short: '4 min late', full: 'Late.' },
      { tone: 'soon', icon: 'clock', short: '', full: 'One more item.' },
    ],
    soon: [{ tone: 'soon', icon: 'clock', short: 'In 5 min', full: 'Coming up.' }],
    note: [
      { tone: 'note', icon: 'bed', short: 'Waiting for bed', full: 'Decided; still in the ED.' },
    ],
  };
  protected readonly needCount = computed(() => this.needs().length + this.feed.offBoard().length);
  /** The groups this filter and search show; "no signs of life" is in the band only. */
  protected readonly groups = computed(() => {
    const q = this.query().trim().toLowerCase();
    const found = q ? this.rows().filter((r) => matches(r, q)) : this.rows();
    const f = this.filter();
    return zoneGroups(inGroup(found, f)).filter((g) => f === 'all' || g.zone === f);
  });
  protected readonly shownCount = computed(() =>
    this.groups().reduce((n, g) => n + g.rows.length, 0),
  );
  /** Patients who need action but this filter leaves out (they are never hidden without a word). */
  protected readonly outside = computed(() =>
    this.filter() === 'all'
      ? 0
      : this.rows().filter(
          (r) => !r.noSignsOfLife && groupOf(r.zone) !== this.filter() && hasAlert(r),
        ).length,
  );
  protected readonly counts = computed(() => {
    const c: Record<ZoneFilter, number> = {
      all: this.rows().length,
      none: 0,
      red: 0,
      yellow: 0,
      green: 0,
    };
    for (const g of zoneGroups(this.rows())) c[g.zone] = g.rows.length;
    return c;
  });
  protected readonly columns = computed(() =>
    this.groups().map((g) => {
      const cap = this.expanded().has(g.zone) ? Infinity : (this.capacity()[g.zone] ?? Infinity);
      return { ...g, ...fitColumn(g.rows, cap) };
    }),
  );

  private readonly lists = viewChildren<ElementRef<HTMLElement>>('colList');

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
    // Columns view: how many cards fit each column, again whenever a column changes size.
    const observer = new ResizeObserver(() => this.#measure());
    effect(() => {
      const lists = this.lists();
      untracked(() => {
        observer.disconnect();
        for (const l of lists) observer.observe(l.nativeElement);
      });
    });
    destroy.onDestroy(() => {
      clearInterval(tick);
      clearInterval(poll);
      observer.disconnect();
      unlisten();
      this.feed.stop();
    });
    void this.#db.getMeta<ZoneFilter>(FILTER_KEY).then((f) => f && this.filter.set(f));
    void this.#db
      .getMeta<Layout>(layoutKey(this.#session.staffId()))
      .then((l) => (l === 'columns' || l === 'table') && this.layout.set(l));
    void this.doctors.load();
    void this.feed.start();
  }

  #measure(): void {
    const next: Partial<Record<GroupZone, number>> = {};
    for (const { nativeElement: ul } of this.lists()) {
      const zone = ul.dataset['z'] as GroupZone;
      // A list the layout does not bound (a narrow board scrolls as a whole) shows every card.
      if (getComputedStyle(ul).overflowY === 'visible') {
        next[zone] = Infinity;
        continue;
      }
      const card = ul.querySelector<HTMLElement>('.zcard');
      const per = (card?.offsetHeight ?? CARD_PX - GAP_PX) + GAP_PX;
      next[zone] = Math.max(1, Math.floor((ul.clientHeight + GAP_PX) / per));
    }
    const was = this.capacity();
    if (GROUPS.some((z) => was[z] !== next[z])) this.capacity.set(next);
  }

  protected setFilter(f: ZoneFilter): void {
    this.filter.set(f);
    void this.#db.setMeta(FILTER_KEY, f);
  }

  protected setLayout(l: Layout): void {
    this.layout.set(l);
    this.expanded.set(new Set());
    void this.#db.setMeta(layoutKey(this.#session.staffId()), l);
  }

  protected expand(z: GroupZone): void {
    this.expanded.update((s) => new Set([...s, z]));
  }

  protected withName(r: BoardRow): string {
    return this.doctors.name(r.doctorId) ?? 'A doctor';
  }

  /** "Dr J Varghese" where the full name does not fit; "A doctor" when this workstation does not know the name. */
  protected withShort(r: BoardRow): string {
    const name = this.doctors.name(r.doctorId);
    return name ? shortDoctor(name) : 'A doctor';
  }

  /** Who triaged (ADR 0022): "by Nurse Asha R" on the row, "Triaged by Nurse Asha R" in its name and tooltip. */
  protected readonly triagedBy = triagedByChip;

  /** The avatar's initials, or "Dr" when the name is unknown (never initials of "A doctor"). */
  protected withInitials(r: BoardRow): string {
    return initials(this.doctors.name(r.doctorId) ?? '') || 'Dr';
  }

  /** The band's words for a late wait ("16 min over"): the row's timer item, so "critical" is never written twice. */
  protected waitItem(r: BoardRow): StatusItem | undefined {
    return this.status()
      .get(r.arrivalId)
      ?.find((s) => s.icon === 'timer' && s.tone !== 'soon');
  }

  /** Card and row line 2: sex and age together, then the complaint in clinician words (never a raw code). */
  protected line2(r: BoardRow): string {
    return [sexAge(r.sex, r.ageYears), r.complaint ? label(r.complaint) : '']
      .filter(Boolean)
      .join(' · ');
  }

  protected moreText(hidden: BoardRow[]): string {
    const t = hidden.map(tokenText);
    return `+${t.length} more: ${t.slice(0, 4).join(', ')}${t.length > 4 ? '…' : ''}`;
  }

  /** A click anywhere on a row or card opens the patient; the token link does the same from the keyboard. */
  protected open(r: BoardRow, e: Event): void {
    if ((e.target as HTMLElement).closest('a, button')) return;
    void this.#router.navigate(['/board', r.arrivalId]);
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected dataAge(): string {
    const at = this.feed.fetchedAt();
    if (!at) return 'never loaded on this workstation';
    const min = Math.floor((this.now() - at) / 60_000);
    return min < 1 ? 'less than a minute ago' : `${min} min ago`;
  }
}

const matches = (r: BoardRow, q: string) =>
  r.token.toLowerCase().includes(q) || r.name.toLowerCase().includes(q);
