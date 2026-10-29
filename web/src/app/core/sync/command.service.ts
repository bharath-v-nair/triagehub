import type { CommandBody, CommandPath, PathParams } from '../api/api';
import { fillPath } from '../api/api';
import { uuidv7 } from '../ids/uuidv7';
import type { LiveDb, OutboxEntry } from '../store/live-db';
import type { SnapshotStore } from '../store/snapshot-store';

/** No signed-in staff member: the app is showing the read-only snapshot tour (S22). */
export class TourModeError extends Error {
  constructor() {
    super('Sign in to make changes; the tour is read-only.');
  }
}

/** The command targets an arrival that exists only in the demo snapshot, which the server doesn't have (S22). */
export class SnapshotTargetError extends Error {
  constructor() {
    super('This arrival is sample data and cannot be changed.');
  }
}

export interface NewCommand<P extends CommandPath> {
  kind: string;
  path: P;
  params: PathParams<P>;
  body: CommandBody<P>;
  /** The arrival the command belongs to (for ordering): the path's arrivalId, or the client id of a new arrival. */
  arrivalId: string;
  clinical: boolean;
  /** Optimistic change to the local store, saved in the same transaction as the outbox row. */
  apply?: (db: LiveDb) => Promise<void>;
}

/** The write path (LLD §3): screen → send → outbox + optimistic local change → SyncWorker. */
export class CommandService {
  constructor(
    private readonly db: LiveDb,
    private readonly snapshot: SnapshotStore,
    private readonly author: () => string | null,
    private readonly afterSave: () => void = () => undefined,
    private readonly now: () => number = Date.now,
  ) {}

  async send<P extends CommandPath>(cmd: NewCommand<P>): Promise<OutboxEntry> {
    const staffId = this.author();
    if (!staffId) throw new TourModeError();
    const pathIds = Object.values(cmd.params as Record<string, string>);
    const pathArrival = (cmd.params as Record<string, string>)['arrivalId'];
    if (pathArrival !== undefined && pathArrival !== cmd.arrivalId) {
      throw new Error('The command arrivalId differs from the path arrivalId.');
    }
    for (const id of new Set([cmd.arrivalId, ...pathIds])) {
      if (await this.snapshot.has(id)) throw new SnapshotTargetError();
    }
    const createdAt = this.now();
    const entry: OutboxEntry = {
      id: uuidv7(createdAt),
      kind: cmd.kind,
      path: fillPath(cmd.path, cmd.params),
      body: cmd.body,
      arrivalId: cmd.arrivalId,
      staffId,
      clinical: cmd.clinical,
      createdAt,
      status: 'pending',
      attempts: 0,
    };
    await this.db.transaction(
      'rw',
      [this.db.outbox, this.db.arrivals, this.db.triages, this.db.ruleVersions, this.db.meta],
      async () => {
        entry.seq = await this.db.outbox.add(entry);
        await cmd.apply?.(this.db);
      },
    );
    this.afterSave();
    return entry;
  }
}
