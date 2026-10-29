import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { TitleCasePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { liveQuery } from 'dexie';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LiveDb } from '../../core/store/live-db';
import { type DeviceDue, type ServerList, mergeRetriage, sortRetriage } from './retriage';
import { type TriagePatient, type TriageSaved, TriageForm } from './triage-form';
import type { ConfirmedZone, Sex } from './triage-command';

type LoadState = 'loading' | 'ok' | 'offline' | 'error' | 'signin';
interface LocalTriage {
  arrivalId: string;
  token: string;
  stub?: boolean;
  zone: DeviceDue['zone'];
  performedAt: string;
  dueAt: string;
  identity?: { name: string; age: string; ageUnit: 'years' | 'months'; sex: Sex | null };
}

const RETRIAGE_KEY = 'retriage';
const RULE_KEY = 'activeRuleVersionId';
const REFRESH_MS = 30_000;
const TICK_MS = 15_000;
const STATE_TEXT = {
  critical: 'Critical',
  overdue: 'Overdue',
  due_soon: 'Due soon',
  on_time: 'On time',
} as const;

const loadState = (e: unknown): LoadState => {
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0 ? 'offline' : status === 401 || status === 403 ? 'signin' : 'error';
};

/**
 * Nurse tablet (design brief: two panes): S4 re-triage list on the left, S3 triage form on the right. The list is the
 * server's, kept on the tablet with the triages saved here, and its timers are worked out on the tablet from the due
 * times, so they keep counting offline (review S12).
 */
@Component({
  selector: 'th-triage-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [TriageForm, TitleCasePipe],
  templateUrl: './triage-screen.html',
  styleUrl: './triage-screen.css',
})
export class TriageScreen {
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);

  protected readonly now = signal(Date.now());
  protected readonly server = signal<ServerList | null>(null);
  protected readonly listState = signal<LoadState>('loading');
  protected readonly local = signal<LocalTriage[]>([]);
  protected readonly unsent = signal<Set<string>>(new Set());
  protected readonly filter = signal<'all' | 'due'>('all');
  protected readonly ruleVersion = signal<Record<string, unknown> | null>(null);
  protected readonly ruleState = signal<LoadState>('loading');
  protected readonly patient = signal<TriagePatient | null>(null);
  protected readonly token = signal('');
  protected readonly savedFor = signal<{
    token: string;
    zone: ConfirmedZone;
    mlcQueued: boolean;
  } | null>(null);
  protected readonly stateText = STATE_TEXT;

  protected readonly rows = computed(() => {
    const latest = new Map<string, LocalTriage>();
    for (const t of this.local()) {
      const seen = latest.get(t.arrivalId);
      if (!seen || seen.performedAt < t.performedAt) latest.set(t.arrivalId, t);
    }
    const device: DeviceDue[] = [...latest.values()].map((t) => ({
      ...t,
      unsent: this.unsent().has(t.arrivalId),
    }));
    return sortRetriage(mergeRetriage(this.server(), device), this.now());
  });
  /** "Due and overdue" drops only the on-time rows: an overdue patient is in both views. */
  protected readonly shown = computed(() =>
    this.rows().filter((r) => this.filter() === 'all' || r.state !== 'on_time'),
  );
  protected readonly dueCount = computed(
    () => this.rows().filter((r) => r.state !== 'on_time').length,
  );

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), TICK_MS);
    const refresh = setInterval(() => void this.#fetchList(), REFRESH_MS);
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
      clearInterval(refresh);
      subs.forEach((s) => s.unsubscribe());
    });
    void this.#loadRules();
    void this.#loadList();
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
      this.ruleState.set(loadState(e));
    }
  }

  async #loadList(): Promise<void> {
    const cached = await this.#db.getMeta<ServerList>(RETRIAGE_KEY);
    if (cached && !this.server()) this.server.set(cached);
    await this.#fetchList();
  }

  async #fetchList(): Promise<void> {
    try {
      const res = await firstValueFrom(
        this.#http.get<{ items?: Schemas['RetriageItem'][] }>(`${API_BASE}/board/retriage`),
      );
      const list: ServerList = { fetchedAt: Date.now(), items: res.items ?? [] };
      this.server.set(list);
      this.listState.set('ok');
      this.now.set(Date.now());
      await this.#db.setMeta(RETRIAGE_KEY, list);
    } catch (e) {
      this.listState.set(loadState(e));
    }
  }

  protected retry(): void {
    void this.#fetchList();
    if (!this.ruleVersion()) void this.#loadRules();
  }

  protected dataAge(): string {
    const at = this.server()?.fetchedAt;
    if (!at) return 'never loaded on this tablet';
    const min = Math.floor((this.now() - at) / 60_000);
    return min < 1 ? 'less than a minute ago' : `${min} min ago`;
  }

  protected minutes(dueAt: string | null): string {
    if (!dueAt) return 'no due time';
    const min = Math.round((Date.parse(dueAt) - this.now()) / 60_000);
    return min >= 0 ? `due in ${min} min` : `${-min} min overdue`;
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  /** By slip token: the list first, then this tablet's records; otherwise a token-linked stub (ADR 0015 B4). */
  protected async openToken(e: Event): Promise<void> {
    e.preventDefault();
    const token = this.token().trim().toUpperCase();
    if (!token) return;
    const row = this.rows().find((r) => r.token.toUpperCase() === token);
    const local = this.#latestLocal((t) => t.token.toUpperCase() === token);
    const arrival = row
      ? null
      : (await this.#db.arrivals.toArray()).find(
          (a) => String(a['token'] ?? '').toUpperCase() === token,
        );
    const arrivalId = row?.arrivalId ?? local?.arrivalId ?? arrival?.arrivalId;
    this.#open(
      {
        arrivalId: arrivalId ?? uuidv7(),
        token,
        stub: !arrivalId || !!(local?.stub && !row),
        retriage: !!(row || local),
      },
      arrival?.['patientLabel'],
    );
    this.token.set('');
  }

  protected openRow(row: { arrivalId: string; token: string }): void {
    this.#open({ arrivalId: row.arrivalId, token: row.token, stub: false, retriage: true });
  }

  #latestLocal(match: (t: LocalTriage) => boolean): LocalTriage | undefined {
    return this.local()
      .filter(match)
      .sort((a, b) => b.performedAt.localeCompare(a.performedAt))[0];
  }

  #open(p: TriagePatient, label?: unknown): void {
    const known = this.#latestLocal((t) => t.arrivalId === p.arrivalId)?.identity;
    this.savedFor.set(null);
    this.patient.set({
      ...p,
      ...known,
      name: known?.name || (typeof label === 'string' ? label : ''),
    });
  }

  protected onSaved(e: TriageSaved): void {
    this.patient.set(null);
    this.savedFor.set({ token: e.patient.token, zone: e.zone, mlcQueued: e.mlcQueued });
  }
}
