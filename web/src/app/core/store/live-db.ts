import Dexie, { type Table } from 'dexie';

/** pending → synced (server stored it), conflict (409: stored on the server, shown to a person), rejected (malformed: a bug, kept and shown). */
export type CommandStatus = 'pending' | 'synced' | 'conflict' | 'rejected';

/** A queued write (ADR 0005). It stays on the device until the server confirms it; nothing ever deletes a pending one. */
export interface OutboxEntry {
  /** Creation order on this device. */
  seq?: number;
  /** Client UUIDv7: the command id and its Idempotency-Key. */
  id: string;
  kind: string;
  path: string;
  body: unknown;
  arrivalId: string;
  /** Author (ADR 0015 B5): whoever is active when it is sent, the command stays theirs. */
  staffId: string;
  clinical: boolean;
  /** Device time at creation, ms. */
  createdAt: number;
  status: CommandStatus;
  attempts: number;
  lastStatus?: number;
  conflictId?: string;
  /** Problem `code` or `title` from the server; never patient data. */
  problem?: string;
  syncedAt?: number;
  /** The server's answer to a stored command (e.g. the arrival with its token), for the screen that sent it. */
  result?: unknown;
}

export interface ArrivalRow {
  arrivalId: string;
  [field: string]: unknown;
}

export interface TriageRow {
  triageId: string;
  arrivalId: string;
  [field: string]: unknown;
}

export interface MetaRow {
  key: string;
  value: unknown;
}

/** The live device store: only data the server has, or commands queued for it. Demo/replay data lives in SnapshotStore (S22). */
export class LiveDb extends Dexie {
  arrivals!: Table<ArrivalRow, string>;
  triages!: Table<TriageRow, string>;
  ruleVersions!: Table<{ ruleVersionId: string; [field: string]: unknown }, string>;
  outbox!: Table<OutboxEntry, number>;
  meta!: Table<MetaRow, string>;

  constructor(name = 'triagehub-live') {
    super(name);
    this.version(1).stores({
      arrivals: 'arrivalId',
      triages: 'triageId, arrivalId',
      ruleVersions: 'ruleVersionId',
      outbox: '++seq, &id, status, arrivalId',
      meta: 'key',
    });
  }

  async getMeta<T>(key: string): Promise<T | undefined> {
    return (await this.meta.get(key))?.value as T | undefined;
  }

  async setMeta(key: string, value: unknown): Promise<void> {
    await this.meta.put({ key, value });
  }
}
