import { TestBed } from '@angular/core/testing';
import { signal } from '@angular/core';
import { resumeSyncOnSignIn } from '../providers';
import { CommandService } from './command.service';
import { FakeServer, freshStores } from './testing';
import { SyncWorker } from './sync-worker';

describe('resumeSyncOnSignIn (ADR 0015 B6)', () => {
  it('sends the waiting queue again once the user has signed in after a 401', async () => {
    const { live, snapshot } = freshStores();
    const server = new FakeServer();
    const worker = new SyncWorker(live, server);
    const staffId = crypto.randomUUID();
    const entry = await new CommandService(live, snapshot, () => staffId).send({
      kind: 'RecordTriage',
      path: '/arrivals/{arrivalId}/triages',
      params: { arrivalId: 'a1' },
      body: {} as never,
      arrivalId: 'a1',
      clinical: true,
    });
    server.script.push(401);
    await worker.drain();
    expect(worker.needsAuth()).toBe(true);

    const session = signal<{ staffId?: string } | null>(null);
    TestBed.runInInjectionContext(() => resumeSyncOnSignIn(session, worker));
    session.set({ staffId });
    TestBed.tick();
    await worker.drain();

    expect(worker.needsAuth()).toBe(false);
    expect(server.received.map((r) => r.key)).toEqual([entry.id, entry.id]);
    expect(worker.pending()).toBe(0);
  });
});
