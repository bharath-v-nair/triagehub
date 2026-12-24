import { uuidv7 } from '../ids/uuidv7';
import { signal } from '@angular/core';
import type { LiveDb, OutboxEntry } from '../store/live-db';
import { backoffMs, classify } from './error-class';

/** A clinical command unsynced this long raises the persistent on-device alarm (ADR 0015 B6, hazard H19). */
export const UNSYNCED_ALARM_MS = 60_000;
const POLL_MS = 15_000;

export interface CommandResponse {
  /** 0 when no response arrived. */
  status: number;
  body?: unknown;
}

export interface CommandTransport {
  post(entry: OutboxEntry, headers: Record<string, string>): Promise<CommandResponse>;
}

/** Runs `send` while holding the device-wide sync lock; other tabs wait their turn. */
export type DeviceLock = <T>(send: () => Promise<T>) => Promise<T>;

/** `navigator.locks` makes one tab at a time the sender (two tabs never post the same queue); without it, run as is. */
export const browserDeviceLock: DeviceLock = (send) =>
  globalThis.navigator?.locks
    ? (globalThis.navigator.locks.request('triagehub-sync', send) as ReturnType<typeof send>)
    : send();

/** Statuses that are not yet on the server, for the alarm. */
const unsynced = (e: OutboxEntry) => e.status === 'pending' || e.status === 'rejected';

/** When the alarm fires for these entries, or null if no clinical command is waiting. */
export function alarmAt(entries: readonly OutboxEntry[]): number | null {
  const oldest = entries
    .filter((e) => e.clinical && unsynced(e))
    .reduce((m, e) => Math.min(m, e.createdAt), Infinity);
  return oldest === Infinity ? null : oldest + UNSYNCED_ALARM_MS;
}

/**
 * Sends the outbox in creation order (LLD §4.5). One pass at a time. A retryable failure for an arrival holds back that
 * arrival's later commands; no response at all ends the pass. Conflicts and rejects stay in the outbox with their status.
 */
export class SyncWorker {
  readonly pending = signal(0);
  /** Not yet accepted by the server (pending or rejected), and when the oldest was saved: reported to the ops view (N33). */
  readonly unsent = signal(0);
  readonly oldestUnsentAt = signal<number | null>(null);
  readonly conflicts = signal(0);
  readonly rejected = signal(0);
  readonly alarm = signal(false);
  readonly needsAuth = signal(false);
  readonly lastSyncAt = signal<number | null>(null);

  #pass: Promise<void> | null = null;
  #again = false;
  #failures = 0;
  #retrying = false;
  #retryTimer: ReturnType<typeof setTimeout> | undefined;
  #alarmTimer: ReturnType<typeof setTimeout> | undefined;
  #pollTimer: ReturnType<typeof setInterval> | undefined;
  readonly #wake = () => void this.drain();

  constructor(
    private readonly db: LiveDb,
    private readonly transport: CommandTransport,
    private readonly now: () => number = Date.now,
    private readonly deviceLock: DeviceLock = browserDeviceLock,
  ) {}

  /** On reconnect, on focus, every 15 s (ADR 0005). */
  start(): void {
    this.#pollTimer = setInterval(this.#wake, POLL_MS);
    globalThis.addEventListener?.('online', this.#wake);
    globalThis.addEventListener?.('focus', this.#wake);
    void this.drain();
  }

  stop(): void {
    clearInterval(this.#pollTimer);
    clearTimeout(this.#retryTimer);
    clearTimeout(this.#alarmTimer);
    globalThis.removeEventListener?.('online', this.#wake);
    globalThis.removeEventListener?.('focus', this.#wake);
  }

  /** After the user signed in again following a 401/403. */
  resumeAfterAuth(): Promise<void> {
    this.needsAuth.set(false);
    return this.drain();
  }

  drain(): Promise<void> {
    if (this.#pass) {
      this.#again = true;
      return this.#pass;
    }
    this.#pass = (async () => {
      try {
        do {
          this.#again = false;
          await this.deviceLock(() => this.#sendPending());
        } while (this.#again && !this.needsAuth() && !this.#retrying);
      } finally {
        this.#pass = null;
        await this.refresh();
      }
    })();
    return this.#pass;
  }

  /** Everything on this device that is not simply stored: waiting, refused, or kept by the server as a conflict. */
  unsettled(): Promise<OutboxEntry[]> {
    return this.db.outbox.where('status').anyOf('pending', 'rejected', 'conflict').sortBy('seq');
  }

  /**
   * A refused command, sent once more (for example after an update of the app). The server wrote nothing for it and answers
   * the old key with the old refusal, so it goes under a new one.
   */
  async sendAgain(seq: number): Promise<void> {
    await this.db.outbox
      .where({ seq, status: 'rejected' })
      .modify({ id: uuidv7(), status: 'pending', problem: undefined });
    await this.drain();
  }

  /** The person has read a conflict: the server keeps it, so this device no longer has to show it. */
  async conflictSeen(seq: number): Promise<void> {
    await this.db.outbox
      .where({ seq, status: 'conflict' })
      .modify({ status: 'synced', syncedAt: this.now() });
    await this.refresh();
  }

  /** Recounts the outbox and re-arms the alarm. */
  async refresh(): Promise<void> {
    const entries = await this.db.outbox.toArray();
    this.pending.set(entries.filter((e) => e.status === 'pending').length);
    const notSent = entries.filter(unsynced);
    this.unsent.set(notSent.length);
    this.oldestUnsentAt.set(
      notSent.length ? notSent.reduce((m, e) => Math.min(m, e.createdAt), Infinity) : null,
    );
    this.conflicts.set(entries.filter((e) => e.status === 'conflict').length);
    this.rejected.set(entries.filter((e) => e.status === 'rejected').length);
    clearTimeout(this.#alarmTimer);
    const at = alarmAt(entries);
    this.alarm.set(at !== null && this.now() >= at);
    if (at !== null && !this.alarm())
      this.#alarmTimer = setTimeout(() => this.alarm.set(true), at - this.now());
  }

  async #sendPending(): Promise<void> {
    if (this.needsAuth()) return;
    const queue = await this.db.outbox.where('status').equals('pending').sortBy('seq');
    const heldBack = new Set<string>();
    let retry = false;
    for (const entry of queue) {
      if (heldBack.has(entry.arrivalId)) continue;
      const res = await this.transport.post(entry, this.#headers(entry));
      const outcome = classify(res.status, (res.body as { code?: string } | undefined)?.code);
      if (outcome === 'auth') {
        this.needsAuth.set(true);
        return;
      }
      if (outcome === 'retry') {
        await this.db.outbox.update(entry.seq!, {
          attempts: entry.attempts + 1,
          lastStatus: res.status,
        });
        retry = true;
        if (res.status === 0) break;
        heldBack.add(entry.arrivalId);
        continue;
      }
      await this.db.outbox.update(entry.seq!, this.#settle(entry, outcome, res));
      this.lastSyncAt.set(this.now());
    }
    // A failed pass waits for its backoff; saves, focus and the poll don't resend early.
    this.#retrying = retry;
    this.#failures = retry ? this.#failures + 1 : 0;
    clearTimeout(this.#retryTimer);
    if (retry) this.#retryTimer = setTimeout(this.#wake, backoffMs(this.#failures));
  }

  #settle(
    entry: OutboxEntry,
    outcome: 'done' | 'conflict' | 'reject',
    res: CommandResponse,
  ): Partial<OutboxEntry> {
    const base = { attempts: entry.attempts + 1, lastStatus: res.status };
    const problem = res.body as { code?: string; title?: string; conflictId?: string } | undefined;
    if (outcome === 'done')
      return { ...base, status: 'synced', syncedAt: this.now(), result: res.body };
    if (outcome === 'conflict')
      return {
        ...base,
        status: 'conflict',
        conflictId: problem?.conflictId,
        problem: problem?.code ?? problem?.title,
      };
    return { ...base, status: 'rejected', problem: problem?.code ?? problem?.title };
  }

  #headers(entry: OutboxEntry): Record<string, string> {
    // No X-User-Activity: sync calls never reset the server's idle timer (ADR 0015 B5).
    return {
      'Idempotency-Key': entry.id,
      'X-Device-Time': new Date(this.now()).toISOString(),
      'X-Staff-Id': entry.staffId,
    };
  }
}
