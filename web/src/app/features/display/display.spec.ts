import {
  type DisplaySnapshot,
  applyChanges,
  fromSnapshot,
  isStale,
  pageOf,
  panels,
} from './display';

const snapshot = (o: Partial<DisplaySnapshot> = {}): DisplaySnapshot => ({
  feedVersion: 10,
  queues: [
    { zone: null, tokens: ['058', '053'] },
    { zone: 'yellow', tokens: ['041'] },
    { zone: 'green', tokens: ['034', '009'] },
  ],
  withDoctor: ['029'],
  ...o,
});

describe('display tokens (ADR 0016, LLD §4.7)', () => {
  it('places tokens by queue, in token order, with Red only ever "with doctor"', () => {
    const p = panels(fromSnapshot(snapshot()));
    expect(p.triage).toEqual(['053', '058']);
    expect(p.yellow).toEqual(['041']);
    expect(p.green).toEqual(['009', '034']);
    expect(p.withDoctor).toEqual(['029']);
  });

  it('orders numbers by value and keeps a stub prefix group after plain tokens', () => {
    const p = panels(
      fromSnapshot(snapshot({ queues: [{ zone: null, tokens: ['D1-08', '100', '99', 'D1-07'] }] })),
    );
    expect(p.triage).toEqual(['99', '100', 'D1-07', 'D1-08']);
  });

  it('moves, adds and removes tokens from newer changes and ignores older ones', () => {
    let b = fromSnapshot(snapshot());
    b = applyChanges(b, [
      { version: 11, token: '053', zone: 'yellow', state: 'waiting' },
      { version: 12, token: '041', zone: null, state: 'with_doctor' },
      { version: 13, token: '034', zone: 'green', state: 'removed' },
      { version: 14, token: '061', zone: null, state: 'waiting' },
      { version: 9, token: '029', zone: null, state: 'removed' },
    ]);
    expect(b.version).toBe(14);
    const p = panels(b);
    expect(p.triage).toEqual(['058', '061']);
    expect(p.yellow).toEqual(['053']);
    expect(p.green).toEqual(['009']);
    expect(p.withDoctor).toEqual(['029', '041']);
  });

  it('never drops a token it cannot place: an unknown state or zone shows as waiting for triage', () => {
    const b = applyChanges(fromSnapshot(snapshot()), [
      { version: 11, token: '070', zone: 'red', state: 'waiting' },
      { version: 12, token: '071', zone: 'yellow', state: 'paused' },
      { version: 13, token: '072', zone: null, state: undefined },
    ] as never);
    const p = panels(b);
    expect(p.triage).toEqual(expect.arrayContaining(['070', '071', '072']));
    expect(p.yellow).toEqual(['041']);
  });

  it('keeps only token, zone and state: anything else in a payload never reaches the screen', () => {
    const b = applyChanges(fromSnapshot(snapshot({ queues: [], withDoctor: [] })), [
      {
        version: 11,
        token: '080',
        zone: null,
        state: 'waiting',
        name: 'Synthetic Name',
        uhid: 'X1',
      },
    ] as never);
    expect(JSON.stringify([...b.tokens])).not.toContain('Synthetic');
    expect([...b.tokens.values()][0]).toEqual({ zone: null, state: 'waiting' });
  });

  it('ignores rows without a token and a snapshot without lists', () => {
    const b = applyChanges(fromSnapshot({}), [{ version: 2, state: 'waiting' }] as never);
    expect(b.tokens.size).toBe(0);
    expect(b.version).toBe(2);
  });
});

describe('paging (15 s per page, the banner never pages)', () => {
  const list = ['1', '2', '3', '4', '5', '6', '7', '8'];
  it('cycles through pages and says which page is shown', () => {
    expect(pageOf(list, 6, 0)).toEqual({
      items: ['1', '2', '3', '4', '5', '6'],
      page: 1,
      pages: 2,
    });
    expect(pageOf(list, 6, 1)).toEqual({ items: ['7', '8'], page: 2, pages: 2 });
    expect(pageOf(list, 6, 2).page).toBe(1);
    expect(pageOf([], 6, 3)).toEqual({ items: [], page: 1, pages: 1 });
  });
});

describe('stale (old data must never look current)', () => {
  const now = 1_000_000;
  it('is live only while the hub is live or a catch-up succeeded recently', () => {
    expect(isStale({ feed: 'ok', live: 'live', lastGoodAt: now - 60_000, now })).toBe(false);
    expect(isStale({ feed: 'ok', live: 'polling', lastGoodAt: now - 5_000, now })).toBe(false);
    expect(isStale({ feed: 'ok', live: 'polling', lastGoodAt: now - 25_000, now })).toBe(true);
    expect(isStale({ feed: 'ok', live: 'connecting', lastGoodAt: null, now })).toBe(true);
  });
  it('is stale at once when the device is offline or the last load failed', () => {
    expect(isStale({ feed: 'ok', live: 'offline', lastGoodAt: now, now })).toBe(true);
    expect(isStale({ feed: 'offline', live: 'live', lastGoodAt: now, now })).toBe(true);
    expect(isStale({ feed: 'error', live: 'live', lastGoodAt: now, now })).toBe(true);
  });
});
