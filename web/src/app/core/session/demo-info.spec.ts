import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { DemoInfoService, demoStartFor, readDemoInfo } from './demo-info';

const info = { pin: '4821', startPage: '/api/v1/dev' };

describe('demo info (demo stacks only)', () => {
  it('takes a 4-digit PIN and a start page on this app’s dev path, nothing else', () => {
    expect(readDemoInfo(info)).toEqual(info);
    expect(readDemoInfo({ pin: '12345', startPage: '/api/v1/dev' })).toBeNull();
    expect(readDemoInfo({ pin: '4821', startPage: 'https://evil.example/api/v1/dev' })).toBeNull();
    expect(readDemoInfo({ pin: '4821', startPage: '//evil.example/api/v1/dev' })).toBeNull();
    expect(readDemoInfo({ pin: '4821', startPage: '/signin' })).toBeNull();
    expect(readDemoInfo({ pin: '4821', startPage: '/api/v1/try' })).toEqual({
      pin: '4821',
      startPage: '/api/v1/try',
    });
    expect(readDemoInfo({ pin: '4821', startPage: '/api/v1/trying' })).toBeNull();
    expect(readDemoInfo(null)).toBeNull();
    expect(readDemoInfo('4821')).toBeNull();
  });

  it('sends a signed-out visitor from the start or sign-in to the start page', () => {
    expect(demoStartFor('/', null, info)).toBe('/api/v1/dev');
    expect(demoStartFor('/signin', null, info)).toBe('/api/v1/dev');
    expect(demoStartFor('/signin?next=1', null, info)).toBe('/api/v1/dev');
    expect(demoStartFor('/display', null, info)).toBe('/api/v1/dev');
    expect(demoStartFor('/display?manual=1', null, info)).toBeNull();
  });

  it('keeps the real sign-in on ?manual, for anyone signed in or paired, elsewhere, and in production', () => {
    expect(demoStartFor('/signin?manual=1', null, info)).toBeNull();
    expect(
      demoStartFor('/signin', { staffId: crypto.randomUUID(), roles: ['Nurse'] }, info),
    ).toBeNull();
    expect(demoStartFor('/signin', { deviceKind: 'display', roles: [] }, info)).toBeNull();
    expect(demoStartFor('/kit', null, info)).toBeNull();
    expect(demoStartFor('/signin', null, null)).toBeNull();
  });

  describe('the service', () => {
    function setup() {
      TestBed.configureTestingModule({
        providers: [provideHttpClient(), provideHttpClientTesting()],
      });
      return {
        service: TestBed.inject(DemoInfoService),
        http: TestBed.inject(HttpTestingController),
      };
    }

    it('asks once and keeps the answer', async () => {
      const { service, http } = setup();
      const first = service.load();
      const second = service.load();
      http.expectOne('/api/v1/dev/info').flush(info);
      http.expectOne('/api/v1/try/info').flush(null, { status: 404, statusText: 'Not Found' });
      expect(await first).toEqual(info);
      expect(await second).toEqual(info);
      expect(service.info()).toEqual(info);
      http.verify();
    });

    it('has nothing where the route does not exist (production)', async () => {
      const { service, http } = setup();
      const loaded = service.load();
      http.expectOne('/api/v1/dev/info').flush(null, { status: 404, statusText: 'Not Found' });
      http.expectOne('/api/v1/try/info').flush(null, { status: 404, statusText: 'Not Found' });
      expect(await loaded).toBeNull();
      expect(service.info()).toBeNull();
    });

    it('falls back to the hosted demo’s own info where the dev route does not exist', async () => {
      const { service, http } = setup();
      const hosted = { pin: '4821', startPage: '/api/v1/try' };
      const loaded = service.load();
      http.expectOne('/api/v1/dev/info').flush(null, { status: 404, statusText: 'Not Found' });
      http.expectOne('/api/v1/try/info').flush(hosted);
      expect(await loaded).toEqual(hosted);
      expect(demoStartFor('/', null, hosted)).toBe('/api/v1/try');
    });

    it('gives up after 3 s, so a server that never answers never holds the sign-in page', async () => {
      vi.useFakeTimers();
      try {
        const { service, http } = setup();
        const loaded = service.load();
        const request = http.expectOne('/api/v1/dev/info');
        await vi.advanceTimersByTimeAsync(3_000);
        const second = http.expectOne('/api/v1/try/info');
        expect(await loaded).toBeNull();
        expect(request.cancelled).toBe(true);
        expect(second.cancelled).toBe(true);
      } finally {
        vi.useRealTimers();
      }
    });
  });
});
