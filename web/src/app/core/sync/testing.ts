import { LiveDb, type OutboxEntry } from '../store/live-db';
import { SnapshotStore } from '../store/snapshot-store';
import type { CommandResponse, CommandTransport } from './sync-worker';

let counter = 0;
/** A database name no other test uses. */
export const uniqueName = (prefix: string) =>
  `${prefix}-${Date.now()}-${++counter}-${Math.random().toString(36).slice(2)}`;

export function freshStores() {
  const liveName = uniqueName('live');
  return {
    liveName,
    live: new LiveDb(liveName),
    snapshot: new SnapshotStore(uniqueName('snapshot')),
  };
}

/** A server that stores each Idempotency-Key once and answers a resend with the first result (ADR 0005). */
export class FakeServer implements CommandTransport {
  readonly received: { key: string; path: string; headers: Record<string, string> }[] = [];
  readonly applied = new Map<string, unknown>();
  /** Answers to give before the normal behaviour, in order. `lost` applies the command but loses the response; a number answers without applying. */
  readonly script: (number | 'normal' | 'lost' | { status: number; body: unknown })[] = [];

  async post(entry: OutboxEntry, headers: Record<string, string>): Promise<CommandResponse> {
    const key = headers['Idempotency-Key'];
    this.received.push({ key, path: entry.path, headers });
    const next = this.script.shift();
    if (next === 'lost') {
      this.applied.set(key, entry.body);
      return { status: 0 };
    }
    if (typeof next === 'number') return { status: next };
    if (next && next !== 'normal') return next;
    if (this.applied.has(key)) return { status: 200 };
    this.applied.set(key, entry.body);
    return { status: 201 };
  }
}
