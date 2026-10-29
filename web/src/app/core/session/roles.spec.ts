import type { Session } from '../api/api';
import { hasAnyRole, homeFor } from './roles';

const staff = (roles: string[], deviceKind = 'tablet'): Session => ({
  staffId: crypto.randomUUID(),
  roles,
  deviceKind,
});

describe('role routing', () => {
  it.each([
    [['Nurse'], '/triage'],
    [['DEO'], '/registration'],
    [['Doctor'], '/board'],
    [['PI'], '/overview'],
    [['HospitalManager'], '/ops'],
    [['Admin'], '/ops'],
  ])('%j lands on %s', (roles, path) => {
    expect(homeFor(staff(roles))).toBe(path);
  });

  it('sends a paired display to the display page whatever else it has', () => {
    expect(homeFor({ deviceKind: 'display' })).toBe('/display');
  });

  it('sends no session to sign-in, and an unknown role to no-access', () => {
    expect(homeFor(null)).toBe('/signin');
    expect(homeFor(staff(['Janitor']))).toBe('/no-access');
  });

  it('checks route roles against the session', () => {
    expect(hasAnyRole(staff(['Nurse']), ['Nurse'])).toBe(true);
    expect(hasAnyRole(staff(['Nurse']), ['Doctor'])).toBe(false);
    expect(hasAnyRole(null, ['Nurse'])).toBe(false);
  });
});
