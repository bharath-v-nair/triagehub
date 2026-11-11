import { pulseCounts } from './ed-pulse';

describe('ED pulse counts (fail safe: a broken answer shows no numbers, never a calmer ED)', () => {
  it('keeps a whole answer', () =>
    expect(pulseCounts({ waiting: 3, red: 0, yellow: 5, green: 8 })).toEqual({
      waiting: 3,
      red: 0,
      yellow: 5,
      green: 8,
    }));
  it.each([
    [null],
    ['18'],
    [{ waiting: 3, red: null, yellow: 5, green: 8 }],
    [{ waiting: 3, yellow: 5, green: 8 }],
    [{ waiting: 3, red: '2', yellow: 5, green: 8 }],
    [{ waiting: 3, red: -1, yellow: 5, green: 8 }],
    [{ waiting: 3, red: 1.5, yellow: 5, green: 8 }],
  ])('drops %j', (body) => expect(pulseCounts(body)).toBeNull());
});

describe('ED pulse longest waits (minutes or none, never a wrong number)', () => {
  const counts = { waiting: 3, red: 1, yellow: 5, green: 8 };
  it('keeps whole minutes and nulls', () =>
    expect(
      pulseCounts({ ...counts, longest: { waiting: 12, red: null, yellow: 48, green: 0 } })
        ?.longest,
    ).toEqual({ waiting: 12, red: null, yellow: 48, green: 0 }));
  it.each([
    [undefined],
    ['48'],
    [{ waiting: 12, red: null, yellow: 48 }],
    [{ waiting: 12, red: -1, yellow: 48, green: 0 }],
    [{ waiting: '12', red: null, yellow: 48, green: 0 }],
  ])('drops the waits but keeps the counts for %j', (longest) => {
    const c = pulseCounts({ ...counts, longest });
    expect(c?.red).toBe(1);
    expect(c?.longest).toBeUndefined();
  });
});
