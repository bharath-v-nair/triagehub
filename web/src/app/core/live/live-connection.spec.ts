import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { API_BASE } from '../api/api';
import { LiveConnection, type LiveState, contactInterceptor } from './live-connection';

describe('what a triage says the device knew (ADR 0037)', () => {
  const at = Date.parse('2026-12-10T05:00:00Z');

  it.each<[LiveState, boolean, string | null]>([
    ['live', true, null],
    ['live', false, '2026-12-10T05:00:00.000Z'],
    ['connecting', true, '2026-12-10T05:00:00.000Z'], // WiFi is up, the server is not
    ['polling', true, '2026-12-10T05:00:00.000Z'],
    ['offline', false, '2026-12-10T05:00:00.000Z'],
  ])('%s, network %s: %s', (state, online, expected) => {
    const live = new LiveConnection(() => online);
    live.state.set(state);
    live.lastDataAt.set(at);
    expect(live.dataAsOf()).toBe(expected);
  });

  it('never in contact: it knew nothing', () =>
    expect(new LiveConnection(() => true).dataAsOf()).toBe('1970-01-01T00:00:00.000Z'));

  it('board data by a plain request is contact; other answers and failures are not', () => {
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([contactInterceptor])),
        provideHttpClientTesting(),
        { provide: LiveConnection, useFactory: () => new LiveConnection(() => true) },
      ],
    });
    const [http, server, live] = [
      TestBed.inject(HttpClient),
      TestBed.inject(HttpTestingController),
      TestBed.inject(LiveConnection),
    ];
    for (const path of ['/session', '/board'])
      http.get(API_BASE + path).subscribe({ error: () => null });
    server.expectOne(`${API_BASE}/session`).flush({});
    server.expectOne(`${API_BASE}/board`).flush('', { status: 503, statusText: 'down' });
    expect(live.lastDataAt()).toBeNull();
    http.get(`${API_BASE}/board`).subscribe();
    server.expectOne(`${API_BASE}/board`).flush({});
    expect(live.lastDataAt()).not.toBeNull();
  });
});
