import { backoffMs, classify } from './error-class';

describe('classify (ADR 0005, ADR 0015 B6)', () => {
  it.each([
    [201, 'done'],
    [200, 'done'],
    [409, 'conflict'],
    [401, 'auth'],
    [403, 'auth'],
    [0, 'retry'],
    [429, 'retry'],
    [500, 'retry'],
    [503, 'retry'],
    [400, 'reject'],
    [415, 'reject'],
    [422, 'reject'],
  ] as const)('%i is %s', (status, expected) => {
    expect(classify(status)).toBe(expected);
  });
});

describe('backoffMs', () => {
  it('waits 1, 2, 5, 15 s, then every 15 s', () => {
    expect([1, 2, 3, 4, 5, 9].map(backoffMs)).toEqual([
      1_000, 2_000, 5_000, 15_000, 15_000, 15_000,
    ]);
  });
});
