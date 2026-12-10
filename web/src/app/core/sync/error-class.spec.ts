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

describe('a death sent without its PIN step (ADR 0027 §2)', () => {
  it('is rejected and shown, never a sign-in prompt that holds back every other command', () => {
    expect(classify(403, 'pin_required')).toBe('reject');
    expect(classify(403, 'not_doctor')).toBe('auth');
  });
});

describe('backoffMs', () => {
  it('waits 1, 2, 5, 15 s, then every 15 s', () => {
    expect([1, 2, 3, 4, 5, 9].map(backoffMs)).toEqual([
      1_000, 2_000, 5_000, 15_000, 15_000, 15_000,
    ]);
  });
});
