import { HttpErrorResponse, type HttpClient } from '@angular/common/http';
import { of, throwError } from 'rxjs';
import { WallBoardFeed } from './wall-board-feed';
import { WallPairing, spaced } from './wall-pairing';

function fakeHttp(answer: () => unknown) {
  const calls: string[] = [];
  const http = {
    get: (url: string) => {
      calls.push(url.replace('/api/v1', ''));
      try {
        return of(answer());
      } catch (e) {
        return throwError(() => e);
      }
    },
  } as unknown as HttpClient;
  return { http, calls };
}
const fail = (status: number) => () => {
  throw new HttpErrorResponse({ status });
};

describe('WallBoardFeed', () => {
  it('reads the whole board and marks it current', async () => {
    const { http } = fakeHttp(() => ({ feedVersion: 4, items: [{ token: '001' }] }));
    const feed = new WallBoardFeed(http, () => 1234);
    await feed.load();
    expect(feed.state()).toBe('ok');
    expect(feed.items().map((i) => i.token)).toEqual(['001']);
    expect(feed.lastGoodAt()).toBe(1234);
  });

  it('a nudge no newer than the board read is ignored; a newer one reads again', async () => {
    const { http, calls } = fakeHttp(() => ({ feedVersion: 10, items: [] }));
    const feed = new WallBoardFeed(http);
    await feed.load();
    feed.nudge({ version: 10 });
    feed.nudge({ version: 11 });
    await feed.load();
    expect(calls.length).toBe(3);
  });

  it('keeps the last board on a failure and says why: offline, unpaired, not a wall board, or an error', async () => {
    let answer: () => unknown = () => ({ feedVersion: 1, items: [{ token: '009' }] });
    const { http } = fakeHttp(() => answer());
    const feed = new WallBoardFeed(http);
    await feed.load();
    for (const [status, state] of [
      [0, 'offline'],
      [401, 'unpaired'],
      [403, 'forbidden'],
      [500, 'error'],
    ] as const) {
      answer = fail(status);
      await feed.load();
      expect(feed.state()).toBe(state);
      expect(feed.items().map((i) => i.token)).toEqual(['009']);
    }
  });

  it('a load during a read reads exactly once more after it', async () => {
    let resolve!: (v: unknown) => void;
    let n = 0;
    const calls: number[] = [];
    const http = {
      get: () => {
        calls.push(++n);
        return n === 1 ? new Promise((r) => (resolve = r)) : of({ feedVersion: 2, items: [] });
      },
    } as unknown as HttpClient;
    const feed = new WallBoardFeed(http);
    const first = feed.load();
    void feed.load();
    void feed.load();
    resolve({ feedVersion: 1, items: [] });
    await first;
    await new Promise((r) => setTimeout(r, 0));
    expect(calls).toEqual([1, 2]);
  });
});

describe('WallPairing', () => {
  it('shows the code in two halves and starts over when the code has expired', async () => {
    const posted: unknown[] = [];
    let n = 0;
    const http = {
      post: (_: string, body: unknown) => {
        posted.push(body);
        return of({ pairingId: `p${++n}`, code: `48291${n}`, pollSecret: 's' });
      },
      get: () => throwError(() => new HttpErrorResponse({ status: 404 })),
    } as unknown as HttpClient;
    const p = new WallPairing(http);
    await p.start();
    expect(spaced(p.code()!)).toBe('482 911');
    expect(await p.poll()).toBe(false);
    expect(p.code()).toBe('482912');
    expect(posted).toEqual([{ kind: 'wall_board' }, { kind: 'wall_board' }]);
  });

  it('is paired once the poll answers 200', async () => {
    const http = {
      post: () => of({ pairingId: 'p', code: '123456', pollSecret: 's' }),
      get: () => of({ status: 200 }),
    } as unknown as HttpClient;
    const p = new WallPairing(http);
    await p.start();
    expect(await p.poll()).toBe(true);
    expect(p.state()).toBe('paired');
  });
});
