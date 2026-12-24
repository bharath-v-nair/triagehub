import { type HttpClient, HttpErrorResponse } from '@angular/common/http';
import { computed, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import type { LiveDb } from '../../core/store/live-db';
import type { BoardItem } from './board';

export type FeedState = 'loading' | 'ok' | 'offline' | 'error' | 'signin';
type Due = Pick<Schemas['RetriageItem'], 'arrivalId' | 'nextRetriageDueAt'>;
export interface Alert {
  triageId?: string;
  reasons: string[];
  confirmedZone?: string;
  serverZone?: string | null;
  /** The slip's token of an unmatched stub triage (it has no board row to show one). */
  stubToken?: string | null;
}
interface AlertData extends Alert {
  arrivalId?: string;
  stubArrivalId?: string | null;
}
/** A stub triage nobody has matched yet is not on the board, but its alert must stay in view (LLD §4.5). */
const keepOffBoard = (a: Alert) => a.reasons.includes('stub_unmatched');
interface Cached {
  items: BoardItem[];
  due: Due[];
  alerts: [string, Alert][];
  version: number | null;
  fetchedAt: number;
}

const CACHE_KEY = 'board';
const REFRESH_MS = 30_000;

const stateOf = (e: unknown): FeedState => {
  const status = e instanceof HttpErrorResponse ? e.status : 0;
  return status === 0 ? 'offline' : status === 401 || status === 403 ? 'signin' : 'error';
};

/**
 * The board's data: `GET /board` plus the due times from `GET /board/retriage`, refreshed on every staff change from
 * the hub, caught up from `GET /changes` by version, and kept on the workstation for an offline start. Triage alerts
 * come from the feed and from each item's `alert` (the latest triage's, ADR 0018, so a board opened later still shows
 * it); they are kept until a newer triage, a disposition or a stub merge of that arrival, or until it leaves the board;
 * an unmatched stub's alert stays although the stub is never on the board.
 */
export class BoardFeed {
  readonly items = signal<BoardItem[]>([]);
  readonly due = signal<Due[]>([]);
  readonly alerts = signal<Map<string, Alert>>(new Map());
  readonly alertIds = computed(() => new Set(this.alerts().keys()));
  /** Alerts for arrivals that are not on the board (unmatched stub triages): shown on their own in the band. */
  readonly offBoard = computed(() => {
    const open = new Set(this.items().map((i) => i.arrivalId));
    return [...this.alerts()].filter(([id]) => !open.has(id)).map(([id, a]) => ({ id, ...a }));
  });
  readonly state = signal<FeedState>('loading');
  readonly fetchedAt = signal<number | null>(null);
  #version: number | null = null;
  /** Counts applied changes, so a load that a change overtook does not bring back an alert the change cleared. */
  #changes = 0;
  #timer: ReturnType<typeof setInterval> | undefined;
  #inflight: Promise<void> | null = null;
  #again = false;

  constructor(
    private readonly http: HttpClient,
    private readonly db: LiveDb,
  ) {}

  async start(): Promise<void> {
    const cached = await this.db.getMeta<Cached>(CACHE_KEY);
    if (cached && this.fetchedAt() === null) {
      this.items.set(cached.items);
      this.due.set(cached.due);
      this.alerts.set(new Map(cached.alerts));
      this.#version = cached.version;
      this.fetchedAt.set(cached.fetchedAt);
    }
    this.#timer = setInterval(() => void this.refresh(), REFRESH_MS);
    await this.refresh();
  }

  stop(): void {
    clearInterval(this.#timer);
  }

  /** Staff changes (hub "change" or GET /changes): note alerts, then reload the board. */
  async apply(changes: unknown[]): Promise<void> {
    this.#changes++;
    const next = new Map(this.alerts());
    for (const c of changes as Schemas['Change'][]) {
      const data = (c?.data ?? {}) as AlertData;
      const id = data.arrivalId ?? c?.entityId;
      if (!id) continue;
      if (c.type === 'TriageAlert')
        next.set(id, {
          triageId: data.triageId,
          reasons: Array.isArray(data.reasons) ? data.reasons : [],
          confirmedZone: data.confirmedZone,
          serverZone: data.serverZone ?? null,
          ...(data.stubToken ? { stubToken: data.stubToken } : {}),
        });
      else if (c.type === 'TriageRecorded' && next.get(id)?.triageId !== data.triageId)
        next.delete(id);
      else if (c.type === 'DispositionRecorded' || c.type === 'ConflictResolved') next.delete(id);
      else if (c.type === 'StubMerged' && data.stubArrivalId) next.delete(data.stubArrivalId);
    }
    this.alerts.set(next);
    await this.refresh();
  }

  async catchUp(): Promise<void> {
    if (this.#version === null) return this.refresh();
    try {
      const res = await firstValueFrom(
        this.http.get<{ changes?: Schemas['Change'][] }>(`${API_BASE}/changes`, {
          params: { since: this.#version },
        }),
      );
      await this.apply(res.changes ?? []);
    } catch (e) {
      // 410: too far behind; the reload below is the whole truth again.
      if (e instanceof HttpErrorResponse && e.status === 410) await this.refresh();
      else this.state.set(stateOf(e));
    }
  }

  /** One load at a time; a request during a load runs once more after it, so the last change is never missed. */
  refresh(): Promise<void> {
    if (this.#inflight) {
      this.#again = true;
      return this.#inflight;
    }
    this.#inflight = this.#load().finally(() => {
      this.#inflight = null;
      if (this.#again) {
        this.#again = false;
        void this.refresh();
      }
    });
    return this.#inflight;
  }

  async #load(): Promise<void> {
    const changesAtStart = this.#changes;
    try {
      const [board, retriage] = await Promise.all([
        firstValueFrom(
          this.http.get<{ feedVersion?: number; items?: BoardItem[] }>(`${API_BASE}/board`),
        ),
        firstValueFrom(
          this.http.get<{ items?: Schemas['RetriageItem'][] }>(`${API_BASE}/board/retriage`),
        ),
      ]);
      const items = board.items ?? [];
      const open = new Set(items.map((i) => i.arrivalId));
      const alerts = new Map(
        [...this.alerts()].filter(([id, a]) => open.has(id) || keepOffBoard(a)),
      );
      // The server's alert is the latest triage's: it replaces an older one kept here. A load that a change overtook
      // adds none (the change queued another load), so a cleared alert never comes back. A null keeps ours (fail safe).
      for (const i of items)
        if (
          changesAtStart === this.#changes &&
          i.arrivalId &&
          i.alert &&
          alerts.get(i.arrivalId)?.triageId !== i.alert.triageId
        )
          alerts.set(i.arrivalId, {
            triageId: i.alert.triageId,
            reasons: Array.isArray(i.alert.reasons) ? i.alert.reasons : [],
            confirmedZone: i.alert.confirmedZone,
            serverZone: i.alert.serverZone ?? null,
          });
      const due = (retriage.items ?? []).map((i) => ({
        arrivalId: i.arrivalId,
        nextRetriageDueAt: i.nextRetriageDueAt,
      }));
      this.#version = board.feedVersion ?? this.#version;
      this.items.set(items);
      this.due.set(due);
      this.alerts.set(alerts);
      this.fetchedAt.set(Date.now());
      this.state.set('ok');
      await this.db.setMeta(CACHE_KEY, {
        items,
        due,
        alerts: [...alerts],
        version: this.#version,
        fetchedAt: Date.now(),
      } satisfies Cached);
    } catch (e) {
      this.state.set(stateOf(e));
    }
  }
}
