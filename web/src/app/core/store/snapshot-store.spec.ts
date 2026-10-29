import { CommandService, SnapshotTargetError, TourModeError } from '../sync/command.service';
import { freshStores } from '../sync/testing';

const STAFF = '0192f000-0000-7000-8000-000000000001';

describe('snapshot store (S22)', () => {
  it('is a separate database with no outbox', async () => {
    const { live, snapshot } = freshStores();
    await snapshot.load({ version: 'v1', arrivals: [{ arrivalId: 'demo-1' }] });
    expect(snapshot.databaseName).not.toBe(live.name);
    expect(snapshot.tableNames()).not.toContain('outbox');
  });

  it('hands out frozen rows', async () => {
    const { snapshot } = freshStores();
    await snapshot.load({ version: 'v1', arrivals: [{ arrivalId: 'demo-1', token: 'T-1' }] });
    const [row] = await snapshot.arrivals();
    expect(Object.isFrozen(row)).toBe(true);
  });

  it('refuses every command during the tour, before sign-in', async () => {
    const { live, snapshot } = freshStores();
    const commands = new CommandService(live, snapshot, () => null);
    await expect(
      commands.send({
        kind: 'RecordTriage',
        path: '/arrivals/{arrivalId}/triages',
        params: { arrivalId: 'x' },
        body: {} as never,
        arrivalId: 'x',
        clinical: true,
      }),
    ).rejects.toBeInstanceOf(TourModeError);
    expect(await live.outbox.count()).toBe(0);
  });

  it('refuses a command for a snapshot arrival even when signed in, and queues nothing', async () => {
    const { live, snapshot } = freshStores();
    await snapshot.load({ version: 'v1', arrivals: [{ arrivalId: 'demo-1' }] });
    const commands = new CommandService(live, snapshot, () => STAFF);
    let applied = false;
    await expect(
      commands.send({
        kind: 'RecordTriage',
        path: '/arrivals/{arrivalId}/triages',
        params: { arrivalId: 'demo-1' },
        body: {} as never,
        arrivalId: 'demo-1',
        clinical: true,
        apply: async () => void (applied = true),
      }),
    ).rejects.toBeInstanceOf(SnapshotTargetError);
    expect(await live.outbox.count()).toBe(0);
    expect(applied).toBe(false);
  });

  it('refuses a command whose path names a snapshot arrival, whatever arrivalId it gives', async () => {
    const { live, snapshot } = freshStores();
    await snapshot.load({ version: 'v1', arrivals: [{ arrivalId: 'demo-1' }] });
    const commands = new CommandService(live, snapshot, () => STAFF);
    const send = (arrivalId: string) =>
      commands.send({
        kind: 'RecordTriage',
        path: '/arrivals/{arrivalId}/triages',
        params: { arrivalId: 'demo-1' },
        body: {} as never,
        arrivalId,
        clinical: true,
      });
    await expect(send('live-1')).rejects.toThrow();
    expect(await live.outbox.count()).toBe(0);
  });
});
