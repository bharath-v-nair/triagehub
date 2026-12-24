import { HttpClient, HttpErrorResponse } from '@angular/common/http';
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
  viewChild,
} from '@angular/core';
import { liveQuery } from 'dexie';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LiveConnection } from '../../core/live/live-connection';
import { triagedByLabel, triagedBySelf } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import { LiveDb } from '../../core/store/live-db';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { boardRows } from '../board/board';
import { BoardFeed } from '../board/board-feed';
import { waitText } from '../board/labels';
import { type DeviceTriage, type NurseRow, nurseGroups, nurseList } from './nurse-list';
import { ProtocolAsk } from './protocol-ask';
import { siteUnit } from './temperature';
import { type TriagePatient, type TriageSaved, TriageForm } from './triage-form';
import type { ConfirmedZone } from './triage-command';

type RuleState = 'loading' | 'ok' | 'offline' | 'error' | 'signin';
type LocalTriage = Omit<DeviceTriage, 'unsent'>;

const RULE_KEY = 'activeRuleVersionId';
const TICK_MS = 15_000;

const ruleState = (e: unknown): RuleState => {
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0 ? 'offline' : status === 401 || status === 403 ? 'signin' : 'error';
};

/**
 * Nurse tablet (design brief: two panes): S4 on the left, every open arrival of the site grouped Not triaged → Red →
 * Yellow → Green, from the board feed (live through the hub) plus the triages saved here; S3 on the right. Timers are
 * worked out on the tablet from the due times, so they keep counting offline (review S12).
 */
@Component({
  selector: 'th-triage-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TriageForm, ZoneChip, Icon, ProtocolAsk],
  templateUrl: './triage-screen.html',
  styleUrl: './triage-screen.css',
})
export class TriageScreen {
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly #session = inject(SessionService);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef);
  protected readonly feed = new BoardFeed(this.#http, this.#db);
  protected readonly live = inject(LiveConnection);

  protected readonly now = signal(Date.now());
  protected readonly local = signal<LocalTriage[]>([]);
  protected readonly unsent = signal<Set<string>>(new Set());
  protected readonly filter = signal<'all' | 'due'>('all');
  protected readonly ruleVersion = signal<Record<string, unknown> | null>(null);
  protected readonly ruleState = signal<RuleState>('loading');
  protected readonly patient = signal<TriagePatient | null>(null);
  protected readonly form = viewChild(TriageForm);
  protected readonly token = signal('');
  protected readonly savedFor = signal<{
    token: string;
    name: string;
    zone: ConfirmedZone;
    mlcQueued: boolean;
    /** "Triaged by Dr X / Nurse Y" (ADR 0022): who saved it, fixed at save time. */
    triagedBy: string;
  } | null>(null);
  protected readonly unit = computed(() => siteUnit(this.#session.session()?.temperatureUnit));

  protected readonly rows = computed(() => {
    const board = boardRows(this.feed.items(), this.feed.due(), this.feed.alertIds(), this.now());
    const device = this.local().map((t) => ({ ...t, unsent: this.unsent().has(t.arrivalId) }));
    const authors = new Map(
      this.feed
        .items()
        .map((i) => [i.arrivalId ?? '', triagedByLabel(i.triagedByName, i.triagedByRole)]),
    );
    return nurseList(board, this.feed.fetchedAt(), device, this.now(), authors);
  });
  /** "Due and overdue" drops only on-time re-triages: a patient waiting for a first triage is due, so stays in view. */
  protected readonly groups = computed(() =>
    nurseGroups(this.rows().filter((r) => this.filter() === 'all' || r.state !== 'on_time')),
  );
  protected readonly dueCount = computed(
    () => this.rows().filter((r) => r.state !== 'on_time').length,
  );
  /** The next patient to see: the top of the first group, most urgent first. */
  protected readonly next = computed(() => nurseGroups(this.rows())[0]?.rows[0] ?? null);

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), TICK_MS);
    const unlisten = this.live.listen((name, payload) => {
      if (name === 'change') void this.feed.apply([payload]);
    });
    // As the board: after a reconnect, or every 10 s while the hub is down, catch up from the feed by version.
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
    const subs = [
      liveQuery(() => this.#db.triages.toArray()).subscribe((rows) =>
        this.local.set(rows as unknown as LocalTriage[]),
      ),
      liveQuery(() => this.#db.outbox.where('status').equals('pending').toArray()).subscribe(
        (rows) =>
          this.unsent.set(
            new Set(rows.filter((r) => r.kind === 'RecordTriage').map((r) => r.arrivalId)),
          ),
      ),
    ];
    destroy.onDestroy(() => {
      clearInterval(tick);
      clearInterval(poll);
      unlisten();
      this.feed.stop();
      subs.forEach((s) => s.unsubscribe());
    });
    void this.#loadRules();
    void this.feed.start();
  }

  async #loadRules(): Promise<void> {
    const id = await this.#db.getMeta<string>(RULE_KEY);
    const cached = id ? await this.#db.ruleVersions.get(id) : undefined;
    if (cached) this.ruleVersion.set(cached);
    try {
      const v = await firstValueFrom(
        this.#http.get<Schemas['RuleVersion'] & Record<string, unknown>>(
          `${API_BASE}/rules/active`,
        ),
      );
      if (!v.ruleVersionId) throw new Error('No rule version id');
      await this.#db.ruleVersions.put({ ...v, ruleVersionId: v.ruleVersionId });
      await this.#db.setMeta(RULE_KEY, v.ruleVersionId);
      this.ruleVersion.set(v);
      this.ruleState.set('ok');
    } catch (e) {
      this.ruleState.set(ruleState(e));
    }
  }

  protected retry(): void {
    void this.feed.refresh();
    if (!this.ruleVersion()) void this.#loadRules();
  }

  protected dataAge(): string {
    const at = this.feed.fetchedAt();
    if (!at) return 'never loaded on this tablet';
    const min = Math.floor((this.now() - at) / 60_000);
    return min < 1 ? 'less than a minute ago' : `${min} min ago`;
  }

  /** The row's timer in words (never colour alone); a first triage counts the wait since arrival. */
  protected timerText(r: NurseRow): string {
    if (r.state === 'awaiting')
      return r.waitingMin === null ? 'waiting' : `waiting ${waitText(r.waitingMin)}`;
    if (!r.dueAt) return 'critical · no due time';
    const min = Math.round((Date.parse(r.dueAt) - this.now()) / 60_000);
    if (r.state === 'on_time') return `in ${min} min`;
    if (r.state === 'due_soon') return min > 0 ? `due in ${min} min` : 'due now';
    return `${r.state === 'critical' ? 'critical · ' : ''}overdue ${Math.max(0, -min)} min`;
  }

  protected timerAttr(r: NurseRow): string {
    return r.state === 'awaiting' ? 'on-time' : r.state.replace('_', '-');
  }

  protected who(r: NurseRow): string {
    const sex = { male: 'M', female: 'F', other: 'O' }[r.sex] ?? '';
    const age = r.ageYears === null ? '' : r.ageYears === 0 ? 'infant' : String(r.ageYears);
    return [sex, age].filter(Boolean).join(' ');
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  /** By slip token: the list first, then the desk's arrivals on this tablet; otherwise a token-linked stub (ADR 0015 B4). */
  protected async openToken(e: Event): Promise<void> {
    e.preventDefault();
    const token = this.token().trim().toUpperCase();
    if (!token) return;
    const row = this.rows().find((r) => r.token.toUpperCase() === token);
    let opened: boolean;
    if (row) {
      opened = this.openRow(row);
    } else {
      const arrival = (await this.#db.arrivals.toArray()).find(
        (a) => String(a['token'] ?? '').toUpperCase() === token,
      );
      opened = this.#open({
        arrivalId: arrival?.arrivalId ?? uuidv7(),
        token,
        stub: !arrival,
        retriage: false,
        name: typeof arrival?.['patientLabel'] === 'string' ? arrival['patientLabel'] : '',
      });
    }
    if (opened) this.token.set('');
  }

  protected openRow(r: NurseRow): boolean {
    const known = this.#latestLocal(r.arrivalId)?.identity;
    const sex = (['male', 'female', 'other', 'unknown'] as const).find((s) => s === r.sex);
    return this.#open({
      arrivalId: r.arrivalId,
      token: r.token,
      stub: r.stub,
      retriage: r.state !== 'awaiting',
      name: r.name || known?.name || '',
      // The desk's age and sex (audit B3); this tablet's only for a stub the desk has not listed yet.
      age: r.ageYears !== null ? String(r.ageYears) : (known?.age ?? ''),
      ageUnit: r.ageYears !== null ? 'years' : (known?.ageUnit ?? 'years'),
      sex: sex ?? (known?.sex as TriagePatient['sex']) ?? null,
      fromDesk: !r.stub,
      arrivedAt: r.arrivedAt,
    });
  }

  #latestLocal(arrivalId: string): LocalTriage | undefined {
    return this.local()
      .filter((t) => t.arrivalId === arrivalId)
      .sort((a, b) => b.performedAt.localeCompare(a.performedAt))[0];
  }

  /** False when the form on screen holds readings that are not saved: it stays, and asks. */
  #open(p: TriagePatient): boolean {
    const now = this.patient();
    const same = now?.arrivalId === p.arrivalId || (now?.stub && p.stub && now.token === p.token);
    if (this.form()?.mayLeave(!same) === false) return !!same;
    this.savedFor.set(null);
    this.patient.set(p);
    return true;
  }

  /** Asked before another screen replaces this one: the half-filled form lives only here. */
  mayLeave(): boolean {
    return (
      !this.form()?.dirty() ||
      confirm('This triage is not saved. Leave it and lose what you entered?')
    );
  }

  /** Back from the form (portrait): the list again, with focus on the patient's row, so the place is not lost. */
  protected backToList(): void {
    const id = this.patient()?.arrivalId;
    this.patient.set(null);
    setTimeout(() =>
      this.#host.nativeElement
        .querySelector<HTMLElement>(`[data-arrival="${CSS.escape(id ?? '')}"]`)
        ?.focus(),
    );
  }

  protected selected(r: NurseRow): boolean {
    return this.patient()?.arrivalId === r.arrivalId;
  }

  protected onSaved(e: TriageSaved): void {
    this.patient.set(null);
    this.savedFor.set({
      token: e.patient.token,
      name: e.patient.name ?? '',
      zone: e.zone,
      mlcQueued: e.mlcQueued,
      triagedBy: triagedBySelf(this.#session.session()),
    });
  }
}
