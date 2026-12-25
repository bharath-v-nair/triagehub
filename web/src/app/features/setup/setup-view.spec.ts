import {
  type Device,
  type Person,
  type Role,
  deviceOrder,
  goodUserName,
  roleName,
  toggled,
  trouble,
} from './setup-view';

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
  canChange: true,
  ...o,
});

describe('setup view', () => {
  it('the role Admin is another job at one hospital', () => {
    expect(roleName('Admin', 's')).toBe('Hospital admin');
    expect(roleName('Admin', null)).toBe('System admin');
  });

  it.each([
    [['Nurse'], 'Doctor', 's', ['Nurse', 'Doctor']],
    [['Nurse', 'Doctor'], 'Nurse', 's', ['Doctor']],
    [['Nurse', 'Doctor'], 'Admin', 's', ['Admin']],
    [['Admin'], 'Nurse', 's', ['Nurse']],
    [['PI'], 'Admin', null, ['PI', 'Admin']],
  ] as [Role[], Role, string | null, Role[]][])('%j and a tap on %s at %s is %j', (a, r, s, b) =>
    expect(toggled(a, r, s)).toEqual(b),
  );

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
