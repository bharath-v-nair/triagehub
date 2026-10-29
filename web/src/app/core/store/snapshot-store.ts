import Dexie, { type Table } from 'dexie';

export interface SnapshotArrival {
  arrivalId: string;
  [field: string]: unknown;
}

export interface SnapshotData {
  /** Feed version or generator run the snapshot was cut from. */
  version: string;
  arrivals: SnapshotArrival[];
}

class SnapshotDb extends Dexie {
  arrivals!: Table<SnapshotArrival, string>;
  meta!: Table<{ key: string; value: unknown }, string>;

  constructor(name: string) {
    super(name);
    // No outbox table: nothing in this database can ever be queued or synced.
    this.version(1).stores({ arrivals: 'arrivalId', meta: 'key' });
  }
}

/**
 * The static synthetic snapshot for the tour before sign-in (ADR 0004 cold start, review S22). A separate IndexedDB
 * database from LiveDb; the app can only replace it whole from the bundled file and read it. Rows come back frozen.
 */
export class SnapshotStore {
  readonly #db: SnapshotDb;

  constructor(name = 'triagehub-snapshot') {
    this.#db = new SnapshotDb(name);
  }

  get databaseName(): string {
    return this.#db.name;
  }

  /** Replaces the whole snapshot with the bundled file's contents. */
  async load(data: SnapshotData): Promise<void> {
    await this.#db.transaction('rw', this.#db.arrivals, this.#db.meta, async () => {
      await this.#db.arrivals.clear();
      await this.#db.arrivals.bulkAdd(data.arrivals);
      await this.#db.meta.put({ key: 'version', value: data.version });
    });
  }

  async arrivals(): Promise<readonly Readonly<SnapshotArrival>[]> {
    return Object.freeze((await this.#db.arrivals.toArray()).map((a) => Object.freeze(a)));
  }

  async has(arrivalId: string): Promise<boolean> {
    return (await this.#db.arrivals.get(arrivalId)) !== undefined;
  }

  tableNames(): string[] {
    return this.#db.tables.map((t) => t.name);
  }

  close(): void {
    this.#db.close();
  }
}
