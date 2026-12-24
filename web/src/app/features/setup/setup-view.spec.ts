import { type Device, type Person, deviceOrder, goodUserName, trouble } from './setup-view';

const person = (o: Partial<Person>): Person => ({
  id: 'a',
  userName: 's01.nurse',
  displayName: 'Nurse S01',
  isActive: true,
  hasPassword: true,
  hasTotp: false,
  roles: ['Nurse'],
  siteId: 's',
  lastShiftAt: null,
  self: false,
  ...o,
});

describe('setup view', () => {
  it.each([
    [{}, null],
    [{ isActive: false, hasPassword: false }, 'Blocked'],
    [{ roles: [] }, 'No role'],
    [{ hasPassword: false }, 'No password'],
    [{ roles: ['PI'], siteId: null }, 'No authenticator key'],
    [{ roles: ['PI'], siteId: null, hasTotp: true }, null],
  ] as [Partial<Person>, string | null][])('%j is stopped by %s', (o, text) =>
    expect(trouble(person(o))).toBe(text),
  );

  it.each([
    ['asha.r', true],
    ['s01.nurse', true],
    ['ab', false],
    ['Asha', false],
    ['two words', false],
    ['asha.', false],
  ])('user name "%s" is good: %s', (name, good) => expect(goodUserName(name)).toBe(good));

  it('lists working devices before revoked ones, in number order', () => {
    const device = (label: string, revokedAt: string | null = null) =>
      ({ label, revokedAt }) as Device;
    expect(
      deviceOrder([device('Desk 10'), device('Desk 1', '2026-12-01'), device('Desk 2')]).map(
        (d) => d.label,
      ),
    ).toEqual(['Desk 2', 'Desk 10', 'Desk 1']);
  });
});
