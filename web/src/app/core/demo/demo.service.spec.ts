import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { LockService } from '../lock/lock.service';
import { SessionService } from '../session/session.service';
import { LiveDb } from '../store/live-db';
import { SyncWorker } from '../sync/sync-worker';
import { uniqueName } from '../sync/testing';
import { DEMO_SCREENS, demoScreenOf } from './demo-screens';
import { DemoService, demoSessionInterceptor, justTapped } from './demo.service';

const NURSE = DEMO_SCREENS.find((s) => s.id === 'nurse')!;

function setup(marked = true) {
  if (marked) {
    const meta = document.createElement('meta');
    meta.name = 'triagehub-demo';
    document.head.append(meta);
  }
  const db = new LiveDb(uniqueName('demo'));
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(withInterceptors([demoSessionInterceptor])),
      provideHttpClientTesting(),
      { provide: LiveDb, useValue: db },
      { provide: SyncWorker, useValue: { drain: async () => undefined } },
    ],
  });
  const demo = TestBed.inject(DemoService);
  const opened: string[] = [];
  demo.go = (path) => void opened.push(path);
  return {
    db,
    demo,
    opened,
    session: TestBed.inject(SessionService),
    http: TestBed.inject(HttpTestingController),
  };
}

afterEach(() => document.querySelector('meta[name="triagehub-demo"]')?.remove());

const next = (http: HttpTestingController, path: string) =>
  vi.waitFor(() => http.expectOne(`/api/v1${path}`));
const refused = (code: string, deviceKind?: string) =>
  [
    { code, deviceKind },
    { status: 401, statusText: 'Unauthorized' },
  ] as const;

describe('the hosted demo', () => {
  it('is off without the mark in index.html', () => {
    expect(setup(false).demo.on).toBe(false);
  });

  it('a tap makes the device, signs the role in and leaves nothing of the last visit', async () => {
    const { db, demo, opened, http } = setup();
    await db.setMeta('locked', true);
    await db.setMeta('roster', [{ session: { staffId: 'old' }, signedInAt: 1 }]);
    await db.arrivals.put({ arrivalId: 'old' });
    const done = demo.open(NURSE);
    (await next(http, '/session')).flush(...refused('session_required', 'laptop'));
    const device = await next(http, '/try/device');
    expect(device.request.body).toEqual({ kind: 'tablet' });
    device.flush({});
    const staffId = crypto.randomUUID();
    (await next(http, '/try/session')).flush({ staffId, roles: ['Nurse'], deviceKind: 'tablet' });
    await done;
    expect(opened).toEqual(['/triage']);
    expect(await db.getMeta('locked')).toBeUndefined();
    expect(await db.getMeta('roster')).toBeUndefined();
    // The next page opens as this person, however slow its own check is; only the first page load may rely on it.
    expect(await db.getMeta('session')).toMatchObject({ staffId });
    expect([justTapped(), justTapped()]).toEqual([true, false]);
    expect(await db.arrivals.count()).toBe(0);
  });

  it('keeps the device when it is the right kind already', async () => {
    const { demo, opened, http } = setup();
    const done = demo.open(NURSE);
    (await next(http, '/session')).flush(...refused('session_idle', 'tablet'));
    (await next(http, '/try/session')).flush({ staffId: 's', roles: ['Nurse'] });
    await done;
    expect(opened).toEqual(['/triage']);
  });

  it('a refused tap says so and can be tried again', async () => {
    const { demo, opened, http } = setup();
    const done = demo.open(NURSE);
    (await next(http, '/session')).flush(null, { status: 429, statusText: 'Too Many Requests' });
    await done;
    expect(demo.problem()).toMatch(/Wait a minute/);
    expect(demo.opening()).toBeNull();
    expect(opened).toEqual([]);
  });

  it('a page that Back brings to life again is loaded anew, so its buttons work', () => {
    const { opened } = setup();
    window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: false }));
    expect(opened).toEqual([]);
    window.dispatchEvent(new PageTransitionEvent('pageshow', { persisted: true }));
    expect(opened).toEqual([window.location.pathname]);
  });

  it('a visitor who taps is not timed out: a sign of life goes out, at most every five minutes', async () => {
    const { session, http } = setup();
    session.session.set({ staffId: 's', roles: ['Nurse'] });
    const later = vi.spyOn(Date, 'now').mockReturnValue(Date.now() + 6 * 60_000);
    window.dispatchEvent(new Event('pointerdown'));
    window.dispatchEvent(new Event('pointerdown'));
    const sign = http.expectOne('/api/v1/session');
    expect(sign.request.headers.get('X-User-Activity')).toBe('1');
    sign.flush({});
    later.mockRestore();
  });

  it('an ended session signs out; a wrong PIN or code does not', async () => {
    const { session, http, demo } = setup();
    session.session.set({ staffId: 's', roles: ['Doctor'] });
    const wrong = session.refresh();
    (await next(http, '/session')).flush(null, { status: 503, statusText: 'Unavailable' });
    expect(await wrong).toBe(false);
    expect(demo.ended()).toBe(false);
    expect(session.staffId()).toBe('s');
    const over = session.refresh();
    (await next(http, '/session')).flush(...refused('session_idle', 'laptop'));
    await over;
    expect(demo.ended()).toBe(true);
    expect(session.session()).toBeNull();
  });
});

describe('LockService on the demo', () => {
  it('never locks: not when idle, hidden or asked, and an old lock is dropped', async () => {
    const db = new LiveDb(uniqueName('demo-lock'));
    await db.setMeta('locked', true);
    const lock = new LockService(db, async () => 'ok', true);
    await lock.restore();
    lock.start(120);
    Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
    Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
    await lock.lock();
    expect(lock.locked()).toBe(false);
    expect(await db.getMeta('locked')).toBeUndefined();
    lock.stop();
  });
});

describe('demoScreenOf', () => {
  it('names the role on show, a TV by its kind, and nothing for a role the demo does not offer', () => {
    expect(demoScreenOf({ staffId: 's', roles: ['DEO'], deviceKind: 'desk' })?.id).toBe('desk');
    expect(demoScreenOf({ roles: [], deviceKind: 'display' })?.id).toBe('tv');
    expect(demoScreenOf({ staffId: 's', roles: ['Admin'], deviceKind: 'laptop' })).toBeNull();
    expect(demoScreenOf(null)).toBeNull();
  });
});
