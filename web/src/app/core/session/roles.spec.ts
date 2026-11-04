import type { Session } from '../api/api';
import { hasAnyRole, homeFor, rerouteAfterRefresh, rerouteFor, roleLabel } from './roles';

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

  describe('after a person switch', () => {
    it('sends the new person home when the screen on show is not theirs', () => {
      expect(rerouteFor('/triage', staff(['DEO']))).toBe('/registration');
      expect(rerouteFor('/board/0193-abc?tab=mlc', staff(['Nurse']))).toBe('/triage');
      expect(rerouteFor('/no-access', staff(['Doctor']))).toBe('/board');
    });

    it('stays on a screen the new person may use, and on sign-in', () => {
      expect(rerouteFor('/triage', staff(['Nurse']))).toBeNull();
      expect(rerouteFor('/board/0193-abc', staff(['Doctor', 'Nurse']))).toBeNull();
      expect(rerouteFor('/signin', staff(['DEO']))).toBeNull();
      expect(rerouteFor('/no-access', staff(['Janitor']))).toBeNull();
    });
  });

  describe('after the start-up server check', () => {
    it('sends a person signed in outside this tab to their home when the screen on show is not theirs', () => {
      const deo = staff(['DEO']);
      expect(rerouteAfterRefresh('/signin', null, deo)).toBe('/registration');
      expect(rerouteAfterRefresh('/', null, deo)).toBe('/registration');
      expect(rerouteAfterRefresh('/registration', deo.staffId!, staff(['Nurse']))).toBe('/triage');
    });

    it('stays put for the same person, for nobody, and on a screen the new person may use', () => {
      const nurse = staff(['Nurse']);
      expect(rerouteAfterRefresh('/signin', nurse.staffId!, nurse)).toBeNull();
      expect(rerouteAfterRefresh('/triage', nurse.staffId!, null)).toBeNull();
      expect(rerouteAfterRefresh('/triage', null, nurse)).toBeNull();
    });
  });
});

describe('role label in the header', () => {
  it.each([
    [['Nurse'], 'Triage nurse'],
    [['Doctor'], 'ED doctor'],
    [['DEO'], 'DEO'],
    [['HospitalManager'], 'Hospital manager'],
    [['Coordinator'], 'Project coordinator'],
  ])('%j reads %s', (roles, label) => {
    expect(roleLabel(staff(roles))).toBe(label);
  });

  it('shows an unknown role as it is, and nothing without a session', () => {
    expect(roleLabel(staff(['Janitor']))).toBe('Janitor');
    expect(roleLabel(null)).toBe('');
  });
});
