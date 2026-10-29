import { ensurePersistentStorage } from './storage-persistence';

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
