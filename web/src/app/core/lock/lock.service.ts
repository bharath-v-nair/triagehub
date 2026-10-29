import { signal } from '@angular/core';
import type { LiveDb } from '../store/live-db';
import { MAX_PIN_FAILURES, hashPin, pinMatches, type PinRecord } from './pin-hash';

/** The server's answer to POST /session/resume; `offline` when no response came back. */
export type OnlineResume = 'ok' | 'wrong' | 'blocked' | 'offline';
export type ResumeResult = 'ok' | 'wrong' | 'blocked' | 'unknown';

const pinKey = (staffId: string) => `pin:${staffId}`;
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
  readonly #onActivity = () => this.#arm();
  readonly #onVisibility = () => {
    if (document.visibilityState === 'hidden') this.lock();
  };

  constructor(
    private readonly db: LiveDb,
    private readonly resumeOnline: (staffId: string, pin: string) => Promise<OnlineResume>,
  ) {}

  start(idleSeconds: number): void {
    this.stop();
    this.#idleMs = idleSeconds * 1000;
    ACTIVITY.forEach((e) => document.addEventListener(e, this.#onActivity, { passive: true }));
    document.addEventListener('visibilitychange', this.#onVisibility);
    this.#arm();
  }

  stop(): void {
    clearTimeout(this.#timer);
    ACTIVITY.forEach((e) => document.removeEventListener(e, this.#onActivity));
    document.removeEventListener('visibilitychange', this.#onVisibility);
  }

  lock(): void {
    clearTimeout(this.#timer);
    this.locked.set(true);
  }

  /** Stores the offline PIN hash at shift sign-in. */
  async rememberPin(staffId: string, pin: string): Promise<void> {
    await this.db.setMeta(pinKey(staffId), await hashPin(pin));
  }

  async resume(staffId: string, pin: string): Promise<ResumeResult> {
    const record = await this.db.getMeta<PinRecord>(pinKey(staffId));
    if (record && record.failures >= MAX_PIN_FAILURES) return 'blocked';
    const online = await this.resumeOnline(staffId, pin);
    let result: ResumeResult;
    if (online !== 'offline') result = online;
    else if (!record) result = 'unknown';
    else result = (await pinMatches(pin, record)) ? 'ok' : 'wrong';

    if (record && result !== 'unknown') {
      const failures =
        result === 'ok' ? 0 : result === 'blocked' ? MAX_PIN_FAILURES : record.failures + 1;
      await this.db.setMeta(pinKey(staffId), { ...record, failures });
      if (failures >= MAX_PIN_FAILURES) result = 'blocked';
    }
    if (result === 'ok') {
      this.locked.set(false);
      this.#arm();
    }
    return result;
  }

  #arm(): void {
    clearTimeout(this.#timer);
    if (!this.locked() && this.#idleMs > 0)
      this.#timer = setTimeout(() => this.lock(), this.#idleMs);
  }
}
