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
