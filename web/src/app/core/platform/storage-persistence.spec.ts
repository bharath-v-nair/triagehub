import { ensurePersistentStorage, storageAtRisk } from './storage-persistence';

const storage = (persisted: boolean, grant: boolean) => {
  const persist = vi.fn(async () => grant);
  return {
    persist,
    manager: { persisted: async () => persisted, persist } as unknown as StorageManager,
  };
};

describe('ensurePersistentStorage', () => {
  it('does not ask again when storage is already persistent', async () => {
    const { manager, persist } = storage(true, true);
    expect(await ensurePersistentStorage(manager)).toBe('protected');
    expect(persist).not.toHaveBeenCalled();
  });

  it('asks, and reports a refusal as not protected', async () => {
    expect(await ensurePersistentStorage(storage(false, true).manager)).toBe('protected');
    expect(await ensurePersistentStorage(storage(false, false).manager)).toBe('not-protected');
  });

  it('reports a browser without the API', async () => {
    expect(await ensurePersistentStorage({} as StorageManager)).toBe('unsupported');
  });
});

describe('storageAtRisk (warn only while unsent work could be lost; workflow defect D3)', () => {
  it('stays quiet with nothing waiting to send, even when the browser may evict storage', () => {
    expect(storageAtRisk({ storage: 'not-protected', savesOffline: true, unsent: 0 })).toBe(false);
  });

  it('warns while work is waiting to send and the browser may evict it', () => {
    expect(storageAtRisk({ storage: 'not-protected', savesOffline: true, unsent: 1 })).toBe(true);
  });

  it('never warns when storage is protected, or for roles that save nothing on the device', () => {
    expect(storageAtRisk({ storage: 'protected', savesOffline: true, unsent: 3 })).toBe(false);
    expect(storageAtRisk({ storage: 'not-protected', savesOffline: false, unsent: 3 })).toBe(false);
  });
});
