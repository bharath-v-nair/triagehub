import { HttpErrorResponse, type HttpClient } from '@angular/common/http';
import { from, of, throwError } from 'rxjs';
import { LiveDb } from '../../core/store/live-db';
import { uuidv7 } from '../../core/ids/uuidv7';
import { BoardFeed } from './board-feed';

/** GET answers by path; a function answer can throw (as an HttpErrorResponse) or change between calls. */
function fakeHttp(answers: Record<string, unknown | (() => unknown)>) {
  const calls: string[] = [];
  const http = {
    get: (url: string, opts?: { params?: Record<string, unknown> }) => {
      const path = url.replace('/api/v1', '');
      calls.push(opts?.params ? `${path}?since=${opts.params['since']}` : path);
      const a = answers[path];
      try {
        return of(typeof a === 'function' ? (a as () => unknown)() : (a ?? {}));
      } catch (e) {
        return throwError(() => e);
      }
    },
  } as unknown as HttpClient;
  return { http, calls };
}

const change = (type: string, data: Record<string, unknown>, version = 2) => ({
  version,
  entity: 'arrival',
  entityId: data['arrivalId'],
  type,
  data,
});

describe('BoardFeed', () => {
  let db: LiveDb;
  beforeEach(() => (db = new LiveDb(`board-feed-${uuidv7()}`)));
  afterEach(() => db.delete());

  it('catches up from the change feed by version after a reconnect', async () => {
    const a = uuidv7();
    let feed: unknown[] = [];
    const { http, calls } = fakeHttp({
      '/board': { feedVersion: 7, items: [{ arrivalId: a, token: '001' }] },
      '/changes': () => ({ feedVersion: 8, changes: feed }),
    });
    const board = new BoardFeed(http, db);
    await board.start();
    board.stop();
    feed = [change('TriageAlert', { arrivalId: a, reasons: ['more_urgent'] }, 8)];
    await board.catchUp();
    expect(calls).toContain('/changes?since=7');
    expect(board.alerts().get(a)?.reasons).toEqual(['more_urgent']);
  });

  it('reloads the board when the feed answers 410', async () => {
    const { http, calls } = fakeHttp({
      '/board': { feedVersion: 3, items: [] },
      '/changes': () => {
        throw new HttpErrorResponse({ status: 410 });
      },
    });
    const board = new BoardFeed(http, db);
    await board.start();
    board.stop();
    const before = calls.filter((c) => c === '/board').length;
    await board.catchUp();
    expect(calls.filter((c) => c === '/board').length).toBe(before + 1);
    expect(board.state()).toBe('ok');
  });

  it('keeps an alert until a newer triage or a disposition of that arrival', async () => {
    const a = uuidv7();
    const { http } = fakeHttp({ '/board': { feedVersion: 1, items: [{ arrivalId: a }] } });
    const board = new BoardFeed(http, db);
    const t1 = uuidv7();
    await board.apply([
      change('TriageAlert', { arrivalId: a, triageId: t1, reasons: ['mismatch'] }),
      change('TriageRecorded', { arrivalId: a, triageId: t1 }),
    ]);
    expect(board.alertIds().has(a)).toBe(true);
    await board.apply([change('TriageRecorded', { arrivalId: a, triageId: uuidv7() })]);
    expect(board.alertIds().has(a)).toBe(false);

    await board.apply([change('TriageAlert', { arrivalId: a, reasons: ['more_urgent'] })]);
    await board.apply([change('DispositionRecorded', { arrivalId: a, kind: 'discharged' })]);
    expect(board.alertIds().has(a)).toBe(false);
  });

  it('shows the latest triage alert from GET /board on a workstation that missed the change', async () => {
    const a = uuidv7();
    const t = uuidv7();
    const alert = {
      triageId: t,
      reasons: ['more_urgent'],
      confirmedZone: 'green',
      serverZone: 'red',
    };
    const { http } = fakeHttp({
      '/board': {
        feedVersion: 4,
        items: [
          { arrivalId: a, zone: 'green', alert },
          { arrivalId: uuidv7(), alert: null },
        ],
      },
    });
    const board = new BoardFeed(http, db);
    await board.start();
    board.stop();
    expect([...board.alertIds()]).toEqual([a]);
    expect(board.alerts().get(a)).toEqual(alert);

    // The same triage recorded again (a replay) keeps it.
    await board.apply([change('TriageRecorded', { arrivalId: a, triageId: t })]);
    expect(board.alertIds().has(a)).toBe(true);
  });

  it("replaces a kept alert with the server's alert of a newer triage", async () => {
    const a = uuidv7();
    const newer = {
      triageId: uuidv7(),
      reasons: ['mismatch'],
      confirmedZone: 'yellow',
      serverZone: 'red',
    };
    const { http } = fakeHttp({
      '/board': { feedVersion: 2, items: [{ arrivalId: a, alert: newer }] },
    });
    const board = new BoardFeed(http, db);
    await board.apply([
      change('TriageAlert', { arrivalId: a, triageId: uuidv7(), reasons: ['more_urgent'] }),
    ]);
    expect(board.alerts().get(a)).toEqual(newer);
  });

  it('never brings back an alert a newer triage cleared while a board load was on its way', async () => {
    const a = uuidv7();
    const t1 = uuidv7();
    const stale = {
      feedVersion: 1,
      items: [
        {
          arrivalId: a,
          alert: {
            triageId: t1,
            reasons: ['more_urgent'],
            confirmedZone: 'green',
            serverZone: 'red',
          },
        },
      ],
    };
    const fresh = { feedVersion: 2, items: [{ arrivalId: a, alert: null }] };
    let release!: () => void;
    const gate = new Promise<void>((r) => (release = r));
    let loads = 0;
    const http = {
      get: (url: string) =>
        url.endsWith('/board')
          ? from(
              (loads++ === 0 ? gate.then(() => stale) : Promise.resolve(fresh)) as Promise<unknown>,
            )
          : of({}),
    } as unknown as HttpClient;
    const board = new BoardFeed(http, db);
    const first = board.refresh();
    const applied = board.apply([change('TriageRecorded', { arrivalId: a, triageId: uuidv7() })]);
    release();
    await first;
    await applied;
    await vi.waitFor(() => expect(loads).toBe(2));
    await vi.waitFor(() => expect(board.state()).toBe('ok'));
    expect(board.alertIds().has(a)).toBe(false);
  });

  it('keeps an unmatched stub triage alert in view although the stub is never on the board', async () => {
    const stub = uuidv7();
    const gone = uuidv7();
    const { http } = fakeHttp({ '/board': { feedVersion: 1, items: [] } });
    const board = new BoardFeed(http, db);
    await board.apply([
      change('TriageAlert', {
        arrivalId: stub,
        reasons: ['stub_unmatched'],
        serverZone: 'red',
        stubToken: 'T-042',
      }),
      change('TriageAlert', { arrivalId: gone, reasons: ['more_urgent'] }),
    ]);
    expect(board.offBoard().map((x) => x.id)).toEqual([stub]);
    expect(board.offBoard()[0].serverZone).toBe('red');
    expect(board.offBoard()[0].stubToken).toBe('T-042');

    await board.apply([
      change('StubMerged', { arrivalId: uuidv7(), stubArrivalId: stub, zone: 'red' }),
    ]);
    expect(board.offBoard()).toEqual([]);
  });
});
