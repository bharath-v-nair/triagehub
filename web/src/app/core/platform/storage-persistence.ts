export type StorageProtection = 'protected' | 'not-protected' | 'unsupported';

/**
 * Asks the browser not to evict the device store (ADR 0005 revision). `persist()` is a request, not a guarantee, so the
 * result is shown on the device-health view; the outbox is a queue, never a backup.
 */
export async function ensurePersistentStorage(
  storage: StorageManager | undefined = globalThis.navigator?.storage,
): Promise<StorageProtection> {
  if (!storage?.persisted || !storage.persist) return 'unsupported';
  try {
    if (await storage.persisted()) return 'protected';
    return (await storage.persist()) ? 'protected' : 'not-protected';
  } catch {
    return 'not-protected';
  }
}
