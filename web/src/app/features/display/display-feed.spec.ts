import { HttpErrorResponse, type HttpClient } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { DisplayFeed } from './display-feed';
import { panels } from './display';

/** GET answers by path; a function answer can throw (as an HttpErrorResponse) or change between calls. */
function fakeHttp(answers: Record<string, unknown | ((since?: unknown) => unknown)>) {
  const calls: string[] = [];
  const http = {
    get: (url: string, opts?: { params?: Record<string, unknown> }) => {
      const path = url.replace('/api/v1', '');
      const since = opts?.params?.['since'];
      calls.push(since === undefined ? path : `${path}?since=${since}`);
      const a = answers[path];
      try {
        return of(typeof a === 'function' ? (a as (s?: unknown) => unknown)(since) : (a ?? {}));
      } catch (e) {
        return throwError(() => e);
      }
    },
  } as unknown as HttpClient;
  return { http, calls };
}

const snap = (feedVersion: number, waiting: string[]) => ({
  feedVersion,
  queues: [{ zone: null, tokens: waiting }],
  withDoctor: [],
});
const fail = (status: number, code?: string) => () => {
  throw new HttpErrorResponse({ status, error: { code } });
};

describe('DisplayFeed', () => {
  it('loads GET /display and reads only display endpoints', async () => {
    const { http, calls } = fakeHttp({ '/display': snap(5, ['012']) });
    const feed = new DisplayFeed(http, () => 1000);
    await feed.load();
    expect(feed.state()).toBe('ok');
    expect(panels(feed.board()).triage).toEqual(['012']);
    expect(feed.lastGoodAt()).toBe(1000);
    expect(calls).toEqual(['/display']);
  });

  it('applies hub pushes, and a push that arrives during a load is not lost', async () => {
    const ref: { feed?: DisplayFeed } = {};
    const { http } = fakeHttp({
      '/display': () => {
        ref.feed?.push({ version: 6, token: '013', zone: 'green', state: 'waiting' });
        return snap(5, ['012']);
      },
    });
    const feed = (ref.feed = new DisplayFeed(http, () => 0));
    await feed.load();
    feed.push({ version: 7, token: '012', zone: null, state: 'with_doctor' });
    const p = panels(feed.board());
    expect(p.green).toEqual(['013']);
    expect(p.withDoctor).toEqual(['012']);
  });

  it('catches up from /display/changes by version, page by page', async () => {
    const { http, calls } = fakeHttp({
      '/display': snap(5, ['012']),
      '/display/changes': (since?: unknown) =>
        since === 5
          ? {
              feedVersion: 505,
              changes: Array.from({ length: 500 }, (_, i) => ({
                version: 6 + i,
                token: `T${i}`,
                zone: null,
                state: 'removed',
              })),
            }
          : {
              feedVersion: 506,
              changes: [{ version: 506, token: '012', zone: 'yellow', state: 'waiting' }],
            },
    });
    const feed = new DisplayFeed(http, () => 0);
    await feed.load();
    await feed.catchUp();
    expect(calls).toEqual(['/display', '/display/changes?since=5', '/display/changes?since=505']);
    expect(panels(feed.board()).yellow).toEqual(['012']);
  });

  it('holds a push that lands during a catch-up, so the rows it missed are not skipped', async () => {
    const ref: { feed?: DisplayFeed } = {};
    const { http } = fakeHttp({
      '/display': snap(5, ['012', '013']),
      '/display/changes': () => {
        ref.feed?.push({ version: 9, token: '020', zone: null, state: 'waiting' });
        return {
          feedVersion: 8,
          changes: [
            { version: 6, token: '012', zone: 'green', state: 'waiting' },
            { version: 8, token: '013', zone: null, state: 'removed' },
          ],
        };
      },
    });
    const feed = (ref.feed = new DisplayFeed(http, () => 0));
    await feed.load();
    await feed.catchUp();
    const p = panels(feed.board());
    expect(p.green).toEqual(['012']);
    expect(p.triage).toEqual(['020']);
    expect(feed.board().version).toBe(9);
  });

  it('ignores a malformed push instead of breaking the screen', async () => {
    const feed = new DisplayFeed(fakeHttp({ '/display': snap(5, ['012']) }).http, () => 0);
    await feed.load();
    feed.push(null);
    feed.push({ version: 6, token: 42, state: 'waiting' });
    expect(panels(feed.board()).triage).toEqual(['012']);
  });

  it('reloads on 410 (too far behind)', async () => {
    let n = 0;
    const { http, calls } = fakeHttp({
      '/display': () => snap(++n * 100, n === 1 ? ['012'] : ['099']),
      '/display/changes': fail(410),
    });
    const feed = new DisplayFeed(http, () => 0);
    await feed.load();
    await feed.catchUp();
    expect(calls).toEqual(['/display', '/display/changes?since=100', '/display']);
    expect(panels(feed.board()).triage).toEqual(['099']);
  });

  it('marks the data offline when the server cannot be reached, keeping the last list for a dimmed view', async () => {
    let down = false;
    const { http } = fakeHttp({
      '/display': snap(5, ['012']),
      '/display/changes': () => (down ? fail(0)() : { feedVersion: 5, changes: [] }),
    });
    let now = 1000;
    const feed = new DisplayFeed(http, () => now);
    await feed.load();
    down = true;
    now = 9000;
    await feed.catchUp();
    expect(feed.state()).toBe('offline');
    expect(feed.lastGoodAt()).toBe(1000);
    expect(panels(feed.board()).triage).toEqual(['012']);
    down = false;
    await feed.catchUp();
    expect(feed.state()).toBe('ok');
    expect(feed.lastGoodAt()).toBe(9000);
  });

  it('a removed display forgets its tokens: it may be paired again for another hospital', async () => {
    let answer: () => unknown = () => ({ feedVersion: 6, changes: [] });
    const { http } = fakeHttp({ '/display': snap(5, ['012']), '/display/changes': () => answer() });
    const feed = new DisplayFeed(http, () => 1000);
    await feed.load();
    answer = fail(401, 'device_revoked');
    await feed.catchUp();
    expect(feed.state()).toBe('unpaired');
    expect(feed.lastGoodAt()).toBeNull();
    expect(feed.board().tokens.size).toBe(0);
    expect(feed.board().version).toBeNull();
  });

  it('a push held while a removal is found out never comes back on the emptied list', async () => {
    const ref: { feed?: DisplayFeed } = {};
    const { http } = fakeHttp({
      '/display': snap(5, ['012']),
      '/display/changes': () => {
        ref.feed?.push({ version: 101, token: '077', zone: null, state: 'waiting' });
        return fail(401, 'device_revoked')();
      },
    });
    const feed = (ref.feed = new DisplayFeed(http, () => 1000));
    await feed.load();
    await feed.catchUp();
    expect(feed.board().tokens.size).toBe(0);
    expect(feed.board().version).toBeNull();
  });

  it('a push after a failed first read does not hide who was already waiting', async () => {
    let answer: () => unknown = fail(500);
    const { http, calls } = fakeHttp({ '/display': () => answer() });
    const feed = new DisplayFeed(http, () => 1000);
    await feed.load();
    feed.push({ version: 101, token: '077', zone: null, state: 'waiting' });
    answer = () => snap(101, ['012', '077']);
    await feed.catchUp();
    expect(calls).toEqual(['/display', '/display']);
    expect(panels(feed.board()).triage).toEqual(['012', '077']);
  });

  it('may pair only a browser the server does not know', async () => {
    for (const [code, state] of [
      ['device_required', 'unpaired'],
      ['session_required', 'denied'],
    ] as const) {
      const feed = new DisplayFeed(fakeHttp({ '/display': fail(401, code) }).http, () => 0);
      await feed.load();
      expect(feed.state()).toBe(state);
    }
  });

  it('tells another kind of device apart from a failure', async () => {
    const denied = new DisplayFeed(fakeHttp({ '/display': fail(403) }).http, () => 0);
    await denied.load();
    expect(denied.state()).toBe('denied');
    const broken = new DisplayFeed(fakeHttp({ '/display': fail(503) }).http, () => 0);
    await broken.load();
    expect(broken.state()).toBe('error');
  });
});
