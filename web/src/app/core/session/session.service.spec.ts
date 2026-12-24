import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import type { Session } from '../api/api';
import { LiveDb } from '../store/live-db';
import { uniqueName } from '../sync/testing';
import { SessionService } from './session.service';

const session = (over: Partial<Session> = {}): Session => ({
  staffId: crypto.randomUUID(),
  displayName: 'Synthetic Nurse',
  roles: ['Nurse'],
  deviceKind: 'tablet',
  shiftExpiresAt: new Date(Date.now() + 3_600_000).toISOString(),
  ...over,
});

function setup() {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(),
      provideHttpClientTesting(),
      { provide: LiveDb, useValue: new LiveDb(uniqueName('session')) },
    ],
  });
  return {
    service: TestBed.inject(SessionService),
    http: TestBed.inject(HttpTestingController),
  };
}

async function answer(http: HttpTestingController, body: Session): Promise<void> {
  (await vi.waitFor(() => http.expectOne('/api/v1/session'))).flush(body);
}

describe('SessionService.refresh', () => {
  it('knows the kind of device from the refusal when nobody is signed in', async () => {
    const { service, http } = setup();
    const done = service.refresh();
    (await vi.waitFor(() => http.expectOne('/api/v1/session'))).flush(
      { code: 'session_required', deviceKind: 'laptop' },
      { status: 401, statusText: 'Unauthorized' },
    );
    await done;
    expect(service.session()).toBeNull();
    expect(service.deviceKind()).toBe('laptop');
  });

  it('adds a person the server says is signed in here to the lock roster (dev sign-in, E1 note)', async () => {
    const { service, http } = setup();
    const fresh = session();
    const done = service.refresh();
    await answer(http, fresh);
    await done;
    // Without this, the lock screen says "Nobody is signed in on this device" and the PIN cannot be used.
    expect((await service.roster()).map((r) => r.session.staffId)).toEqual([fresh.staffId]);
  });

  it('keeps one roster entry per person and the original sign-in time', async () => {
    const { service, http } = setup();
    const known = session();
    await service.adopt(known, 1000);
    const done = service.refresh();
    await answer(http, { ...known, displayName: 'Synthetic Nurse (renamed)' });
    await done;
    const roster = await service.roster();
    expect(roster).toHaveLength(1);
    expect(roster[0].signedInAt).toBe(1000);
  });

  it.each([
    ['device_required', true],
    ['device_revoked', true],
    ['session_required', false],
  ])('a 401 with %s: the device is unknown = %s', async (code, unknown) => {
    const { service, http } = setup();
    const done = service.refresh();
    (await vi.waitFor(() => http.expectOne((r) => r.url.endsWith('/session')))).flush(
      { code },
      { status: 401, statusText: 'Unauthorized' },
    );
    await done;
    expect(service.unknownDevice()).toBe(unknown);
  });
});
