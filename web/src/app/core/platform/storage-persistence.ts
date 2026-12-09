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

/**
 * The top bar's "storage not protected" warning (hazard H7): only while work is waiting to send (pending or rejected) on a
 * role that saves on the device, since that is all an eviction could lose. With nothing queued it would read as an error on
 * every screen of a fresh browser (workflow defect D3); the device-health view still shows the protection state.
 */
export function storageAtRisk(s: {
  storage: StorageProtection | null | undefined;
  savesOffline: boolean;
  unsent: number;
}): boolean {
  return s.storage === 'not-protected' && s.savesOffline && s.unsent > 0;
}
