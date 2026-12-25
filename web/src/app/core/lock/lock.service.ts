import { signal } from '@angular/core';
import { liveQuery } from 'dexie';
import type { LiveDb } from '../store/live-db';
import { MAX_PIN_FAILURES, hashPin, pinMatches, type PinRecord } from './pin-hash';

/** The server's answer to POST /session/resume; `offline` when no response came back; `no_shift` when this person has no
 * open shift on this device (not a PIN check, so never counted as a wrong PIN). */
export type OnlineResume = 'ok' | 'wrong' | 'blocked' | 'no_shift' | 'offline';
export type ResumeResult = 'ok' | 'wrong' | 'blocked' | 'no_shift' | 'unknown';

const pinKey = (staffId: string) => `pin:${staffId}`;
/** Kept in `meta` so a reload of a locked device comes back locked. */
const LOCKED_KEY = 'locked';
const ACTIVITY = ['pointerdown', 'keydown', 'wheel', 'touchstart'] as const;

/**
 * Lock is "hide", not "log out" (ADR 0009, LLD §4.6): after the device's idle time, on the Lock button, or when the
 * page is hidden, patient views are blanked. Drafts and the outbox stay. Resume = name + PIN, checked by the server when
 * online and against the local PBKDF2 hash when offline; 5 wrong PINs need a full sign-in.
 */
export class LockService {
  readonly locked = signal(false);
  #idleMs = 0;
  #timer: ReturnType<typeof setTimeout> | undefined;
  #otherTabs: { unsubscribe(): void } | undefined;
  readonly #onActivity = () => this.#arm();
  readonly #onVisibility = () => {
    if (document.visibilityState === 'hidden') void this.lock();
  };

  constructor(
    private readonly db: LiveDb,
    private readonly resumeOnline: (staffId: string, pin: string) => Promise<OnlineResume>,
    /** The hosted demo (ADR 0052): this device never locks, and a lock kept from before is dropped. */
    private readonly never = false,
  ) {}

  /** `idleSeconds` exactly 0 (a deployment that sets `Auth:IdleHideSeconds:<kind>` to 0, e.g. the local demo stack) turns
   * off both automatic locks, idle and page-hidden; the Lock button still works. Any other value keeps the page-hidden lock. */
  start(idleSeconds: number): void {
    this.stop();
    this.#idleMs = idleSeconds * 1000;
    if (idleSeconds === 0 || this.never) return;
    ACTIVITY.forEach((e) => document.addEventListener(e, this.#onActivity, { passive: true }));
    document.addEventListener('visibilitychange', this.#onVisibility);
    this.#arm();
  }

  stop(): void {
    clearTimeout(this.#timer);
    ACTIVITY.forEach((e) => document.removeEventListener(e, this.#onActivity));
    document.removeEventListener('visibilitychange', this.#onVisibility);
  }

  lock(): Promise<void> {
    clearTimeout(this.#timer);
    if (this.never) return Promise.resolve();
    this.locked.set(true);
    return this.db.setMeta(LOCKED_KEY, true);
  }

  /** At start-up, before any screen renders. Then, for the app's lifetime, a lock in another tab of
   * this device locks this one too (start/stop only arm the idle timer). */
  async restore(): Promise<void> {
    if (this.never) return void (await this.db.meta.delete(LOCKED_KEY));
    if (await this.db.getMeta<boolean>(LOCKED_KEY)) this.lock();
    this.#otherTabs?.unsubscribe();
    this.#otherTabs = liveQuery(() => this.db.getMeta<boolean>(LOCKED_KEY)).subscribe((locked) => {
      if (locked === true && !this.locked()) {
        clearTimeout(this.#timer);
        this.locked.set(true);
      }
    });
  }

  /** A full shift sign-in from the lock screen also unlocks. */
  async unlockAfterSignIn(): Promise<void> {
    await this.db.setMeta(LOCKED_KEY, false);
    this.locked.set(false);
    this.#arm();
  }

  /** Stores the offline PIN hash at shift sign-in. */
  async rememberPin(staffId: string, pin: string): Promise<void> {
    await this.db.setMeta(pinKey(staffId), await hashPin(pin));
  }

  /** Wrong PINs left on this device before a full shift sign-in is needed (null when no PIN is stored here). */
  async triesLeft(staffId: string): Promise<number | null> {
    const record = await this.db.getMeta<PinRecord>(pinKey(staffId));
    return record ? Math.max(0, MAX_PIN_FAILURES - record.failures) : null;
  }

  /** `beforeUnlock` runs on success before patient data shows (e.g. making the resumed person the author). */
  async resume(
    staffId: string,
    pin: string,
    beforeUnlock: () => Promise<void> = async () => undefined,
  ): Promise<ResumeResult> {
    const record = await this.db.getMeta<PinRecord>(pinKey(staffId));
    if (record && record.failures >= MAX_PIN_FAILURES) return 'blocked';
    const online = await this.resumeOnline(staffId, pin);
    let result: ResumeResult;
    if (online !== 'offline') result = online;
    else if (!record) result = 'unknown';
    else result = (await pinMatches(pin, record)) ? 'ok' : 'wrong';

    if (record && result !== 'unknown' && result !== 'no_shift') {
      const failures =
        result === 'ok' ? 0 : result === 'blocked' ? MAX_PIN_FAILURES : record.failures + 1;
      await this.db.setMeta(pinKey(staffId), { ...record, failures });
      if (failures >= MAX_PIN_FAILURES) result = 'blocked';
    }
    if (result === 'ok') {
      await beforeUnlock();
      await this.db.setMeta(LOCKED_KEY, false);
      this.locked.set(false);
      this.#arm();
    }
    return result;
  }

  #arm(): void {
    clearTimeout(this.#timer);
    if (!this.locked() && this.#idleMs > 0)
      this.#timer = setTimeout(() => void this.lock(), this.#idleMs);
  }
}
