import { LiveDb } from '../store/live-db';
import { uniqueName } from '../sync/testing';
import { LockService, type OnlineResume } from './lock.service';

const STAFF = crypto.randomUUID();

function setup(online: OnlineResume = 'offline') {
  const db = new LiveDb(uniqueName('lock'));
  const calls: string[] = [];
  const lock = new LockService(db, async (_staff, pin) => {
    calls.push(pin);
    return online;
  });
  return { db, lock, calls };
}

afterEach(() => vi.useRealTimers());

describe('LockService (ADR 0009)', () => {
  it('hides patient data after the idle time, and activity restarts the timer', () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { lock } = setup();
    lock.start(120);
    vi.advanceTimersByTime(119_000);
    document.dispatchEvent(new Event('pointerdown'));
    vi.advanceTimersByTime(119_000);
    expect(lock.locked()).toBe(false);
    vi.advanceTimersByTime(1_000);
    expect(lock.locked()).toBe(true);
    lock.stop();
  });

  it('locks when the page is hidden', () => {
    const { lock } = setup();
    lock.start(120);
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
    expect(lock.locked()).toBe(true);
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
    lock.stop();
  });

  it('with idle time 0, neither idle nor a hidden page locks; the Lock button still does', async () => {
    vi.useFakeTimers({ toFake: ['setTimeout', 'clearTimeout'] });
    const { lock } = setup();
    lock.start(0);
    vi.advanceTimersByTime(3_600_000);
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
    expect(lock.locked()).toBe(false);
    await lock.lock();
    expect(lock.locked()).toBe(true);
    lock.stop();
  });

  it('a person with no open shift on this device is told to sign in, and it is not counted as a wrong PIN', async () => {
    const { lock } = setup('no_shift');
    await lock.rememberPin(STAFF, '4821');
    lock.lock();
    expect(await lock.resume(STAFF, '4821')).toBe('no_shift');
    expect(lock.locked()).toBe(true);
    expect(await lock.triesLeft(STAFF)).toBe(5);
  });

  it('resumes offline with the PIN checked against the local hash', async () => {
    const { lock } = setup('offline');
    await lock.rememberPin(STAFF, '4821');
    lock.lock();
    expect(await lock.resume(STAFF, '1111')).toBe('wrong');
    expect(lock.locked()).toBe(true);
    expect(await lock.resume(STAFF, '4821')).toBe('ok');
    expect(lock.locked()).toBe(false);
  });

  it('cannot resume offline someone who did not sign in on this device this shift', async () => {
    const { lock } = setup('offline');
    lock.lock();
    expect(await lock.resume(crypto.randomUUID(), '4821')).toBe('unknown');
    expect(lock.locked()).toBe(true);
  });

  it('blocks the PIN after 5 wrong tries, even when a right one follows', async () => {
    const { lock, calls } = setup('offline');
    await lock.rememberPin(STAFF, '4821');
    lock.lock();
    for (let i = 0; i < 4; i++) expect(await lock.resume(STAFF, '0000')).toBe('wrong');
    expect(await lock.resume(STAFF, '0000')).toBe('blocked');
    expect(await lock.resume(STAFF, '4821')).toBe('blocked');
    expect(calls).toHaveLength(5);
    expect(lock.locked()).toBe(true);
  });

  it('takes the server answer when online', async () => {
    const { lock } = setup('ok');
    lock.lock();
    expect(await lock.resume(STAFF, '4821')).toBe('ok');
    expect(lock.locked()).toBe(false);
  });

  it('comes back locked after a reload of a locked device, and unlocked once resumed', async () => {
    const { db, lock } = setup('ok');
    await lock.lock();
    const reloaded = new LockService(db, async () => 'ok');
    await reloaded.restore();
    expect(reloaded.locked()).toBe(true);
    expect(await reloaded.resume(STAFF, '4821')).toBe('ok');
    const again = new LockService(db, async () => 'ok');
    await again.restore();
    expect(again.locked()).toBe(false);
  });

  it('locks every other tab of the device when one tab locks', async () => {
    const { db, lock } = setup();
    const otherTab = new LockService(new LiveDb(db.name), async () => 'ok');
    await otherTab.restore();
    expect(otherTab.locked()).toBe(false);
    await lock.lock();
    await vi.waitFor(() => expect(otherTab.locked()).toBe(true));
  });
});
