import { LiveDb, type OutboxEntry } from '../store/live-db';
import { UUID_V7 } from '../ids/uuidv7';
import { CommandService } from './command.service';
import { FakeServer, freshStores } from './testing';
import { SyncWorker, UNSYNCED_ALARM_MS } from './sync-worker';

const STAFF = '0192f000-0000-7000-8000-000000000001';

function setup() {
  const { live, snapshot, liveName } = freshStores();
  const server = new FakeServer();
  const worker = new SyncWorker(live, server);
  const commands = new CommandService(live, snapshot, () => STAFF);
  const triage = (arrivalId: string, n = 0) =>
    commands.send({
      kind: 'RecordTriage',
      path: '/arrivals/{arrivalId}/triages',
      params: { arrivalId },
      body: { performedAt: new Date().toISOString(), note: n } as never,
      arrivalId,
      clinical: true,
      apply: (db) =>
        db.triages.put({ triageId: `t-${arrivalId}-${n}`, arrivalId }).then(() => undefined),
    });
  return { live, liveName, snapshot, server, worker, commands, triage };
}

afterEach(() => vi.useRealTimers());

describe('local save (N10)', () => {
  it('saves the command and its optimistic change on the device in under 100 ms', async () => {
    const { live, triage } = setup();
    await triage('a1'); // warm-up opens the database
    const started = performance.now();
    const entry = await triage('a1', 1);
    expect(performance.now() - started).toBeLessThan(100);
    expect(entry.id).toMatch(UUID_V7);
    expect(await live.outbox.where('id').equals(entry.id).count()).toBe(1);
    expect(await live.triages.get('t-a1-1')).toBeDefined();
  });
});

describe('queue survives reload (N11)', () => {
  it('keeps queued commands with their idempotency keys across a new database connection', async () => {
    const { live, liveName, server, triage } = setup();
    const sent = [await triage('a1'), await triage('a2'), await triage('a3')];
    live.close();

    const reopened = new LiveDb(liveName);
    await new SyncWorker(reopened, server).drain();

    expect(server.received.map((r) => r.key)).toEqual(sent.map((e) => e.id));
    expect((await reopened.outbox.toArray()).every((e) => e.status === 'synced')).toBe(true);
  });
});

describe('drain (N12, N13)', () => {
  it('sends 100 queued commands in creation order with no duplicates, within 30 s', async () => {
    const { live, server, worker, triage } = setup();
    const queued = [];
    for (let i = 0; i < 100; i++) queued.push(await triage(`a${i % 7}`, i));
    // Two responses get lost after the server applied the command: the resend must not create a second record.
    server.script.push('normal', 'lost', 'normal', 'lost');

    const started = performance.now();
    for (
      let pass = 0;
      pass < 5 && (await live.outbox.where('status').equals('pending').count()) > 0;
      pass++
    )
      await worker.drain();
    expect(performance.now() - started).toBeLessThan(30_000);

    expect(server.applied.size).toBe(100);
    const firstSendOrder = [...new Set(server.received.map((r) => r.key))];
    expect(firstSendOrder).toEqual(queued.map((e) => e.id));
    expect(await live.outbox.where('status').equals('synced').count()).toBe(100);
    expect(worker.pending()).toBe(0);
    worker.stop();
  });

  it('sends the device time and author, and never the user-activity header', async () => {
    const { server, worker, triage } = setup();
    await triage('a1');
    await worker.drain();
    const { headers } = server.received[0];
    expect(headers['X-Staff-Id']).toBe(STAFF);
    expect(new Date(headers['X-Device-Time']).toString()).not.toBe('Invalid Date');
    expect(headers).not.toHaveProperty('X-User-Activity');
  });

  it('holds back later commands for an arrival whose earlier command must be retried, and sends the others', async () => {
    const { live, server, worker, triage } = setup();
    const a1 = await triage('a1', 1);
    const a2 = await triage('a1', 2);
    const b1 = await triage('b1', 1);
    server.script.push(503);
    await worker.drain();
    expect(server.received.map((r) => r.key)).toEqual([a1.id, b1.id]);
    expect((await live.outbox.get(a2.seq!))!.status).toBe('pending');
    worker.stop();
  });

  it('stops the pass when no response comes back, keeps everything queued and retries after 1 s', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval'] });
    const { live, server, worker, triage } = setup();
    await triage('a1');
    await triage('a2');
    server.script.push(0);
    await worker.drain();
    expect(server.received).toHaveLength(1);
    expect(await live.outbox.where('status').equals('pending').count()).toBe(2);

    await vi.advanceTimersByTimeAsync(1_000);
    await worker.drain();
    expect(await live.outbox.where('status').equals('synced').count()).toBe(2);
    worker.stop();
  });
});

describe('conflicts and rejects (N13)', () => {
  it('records a 409 as a conflict that is shown, keeps the command unchanged, and carries on', async () => {
    const { live, server, worker, triage } = setup();
    const first = await triage('a1');
    const second = await triage('a2');
    server.script.push({ status: 409, body: { code: 'disposition_exists', conflictId: 'c-1' } });
    await worker.drain();

    const stored = (await live.outbox.get(first.seq!))!;
    expect(stored.status).toBe('conflict');
    expect(stored.conflictId).toBe('c-1');
    expect(stored.body).toEqual(first.body);
    expect(worker.conflicts()).toBe(1);
    expect((await live.outbox.get(second.seq!))!.status).toBe('synced');
  });

  it('keeps a malformed (422) command as rejected instead of dropping it', async () => {
    const { live, server, worker, triage } = setup();
    const entry = await triage('a1');
    server.script.push({ status: 422, body: { title: 'Idempotency key reused' } });
    await worker.drain();
    expect((await live.outbox.get(entry.seq!))!.status).toBe('rejected');
    expect(worker.rejected()).toBe(1);
  });

  it('sends a refused command again under a new key: the server repeats its answer to the old one', async () => {
    const { live, server, worker, triage } = setup();
    const entry = await triage('a1');
    server.script.push({ status: 422, body: { title: 'Unknown rule version' } });
    await worker.drain();
    await worker.sendAgain(entry.seq!);
    const [first, second] = server.received.map((r) => r.key);
    expect(first).toBe(entry.id);
    expect(second).toMatch(UUID_V7);
    expect(second).not.toBe(first);
    expect((await live.outbox.get(entry.seq!))!.status).toBe('synced');
    expect(await worker.unsettled()).toEqual([]);
  });

  it('asks for sign-in on 401 and then retries the same command automatically', async () => {
    const { server, worker, triage } = setup();
    const entry = await triage('a1');
    server.script.push(401);
    await worker.drain();
    expect(worker.needsAuth()).toBe(true);
    expect(worker.pending()).toBe(1);

    await worker.resumeAfterAuth();
    expect(server.received.map((r) => r.key)).toEqual([entry.id, entry.id]);
    expect(worker.pending()).toBe(0);
  });
});

describe('unsynced alarm (ADR 0015 B6)', () => {
  it('fires when a clinical command has been unsynced for 60 s, and clears once it syncs', async () => {
    vi.useFakeTimers({
      toFake: ['setTimeout', 'clearTimeout', 'setInterval', 'clearInterval', 'Date'],
    });
    const { server, worker, triage } = setup();
    await triage('a1');
    server.script.push(0);
    await worker.drain();
    expect(worker.alarm()).toBe(false);

    await vi.advanceTimersByTimeAsync(UNSYNCED_ALARM_MS - 1);
    expect(worker.alarm()).toBe(false);
    server.script.push(0, 0, 0, 0, 0, 0, 0, 0); // the retries during the minute fail too
    await vi.advanceTimersByTimeAsync(1);
    expect(worker.alarm()).toBe(true);

    server.script.length = 0;
    await worker.drain();
    expect(worker.alarm()).toBe(false);
    worker.stop();
  });

  it('does not fire for a non-clinical command', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout', 'Date'] });
    const { live, snapshot, server } = setup();
    const worker = new SyncWorker(live, server);
    await new CommandService(live, snapshot, () => STAFF).send({
      kind: 'Lock',
      path: '/session/lock',
      params: {},
      body: undefined as never,
      arrivalId: '-',
      clinical: false,
    });
    server.script.push(0);
    await worker.drain();
    await vi.advanceTimersByTimeAsync(UNSYNCED_ALARM_MS * 2);
    expect(worker.alarm()).toBe(false);
    worker.stop();
  });
});

describe('what the device reports to the ops view (S7, N33)', () => {
  it('counts pending and rejected commands as unsent, with the oldest save time, and clears when all are sent', async () => {
    const { server, worker, triage } = setup();
    const first = await triage('a1');
    await triage('a2');
    server.script.push(422, 0);
    await worker.drain();
    expect(worker.unsent()).toBe(2);
    expect(worker.oldestUnsentAt()).toBe(first.createdAt);

    const clean = setup();
    await clean.triage('b1');
    await clean.worker.drain();
    expect(clean.worker.unsent()).toBe(0);
    expect(clean.worker.oldestUnsentAt()).toBeNull();
  });
});

describe('one sync worker per device (two tabs)', () => {
  /** navigator.locks for two tabs of one browser: one holder at a time, the rest wait in order. */
  function sharedDeviceLock() {
    let tail = Promise.resolve();
    return <T>(run: () => Promise<T>): Promise<T> => {
      const result = tail.then(run);
      tail = result.then(
        () => undefined,
        () => undefined,
      );
      return result;
    };
  }

  it('never lets two tabs send the same queue at once', async () => {
    const { live, liveName, server, triage } = setup();
    for (let i = 0; i < 5; i++) await triage(`a${i}`);
    let inFlight = 0;
    let maxInFlight = 0;
    const slow = {
      post: async (entry: OutboxEntry, headers: Record<string, string>) => {
        maxInFlight = Math.max(maxInFlight, ++inFlight);
        await new Promise((r) => setTimeout(r, 1));
        inFlight--;
        return server.post(entry, headers);
      },
    };
    const deviceLock = sharedDeviceLock();
    const tabA = new SyncWorker(live, slow, Date.now, deviceLock);
    const tabB = new SyncWorker(new LiveDb(liveName), slow, Date.now, deviceLock);

    await Promise.all([tabA.drain(), tabB.drain()]);

    expect(maxInFlight).toBe(1);
    const keys = server.received.map((r) => r.key);
    expect(new Set(keys).size).toBe(keys.length);
    expect(keys).toHaveLength(5);
  });
});

describe('server answer', () => {
  it('keeps the body of a stored command for the screen that sent it', async () => {
    const { live, server, worker, triage } = setup();
    server.script.push({ status: 201, body: { token: '056' } });
    const entry = await triage('a1');
    await worker.drain();
    expect((await live.outbox.where('id').equals(entry.id).first())?.result).toEqual({
      token: '056',
    });
  });
});
