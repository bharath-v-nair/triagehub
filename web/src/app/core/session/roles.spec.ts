import type { Session } from '../api/api';
import {
  RAIL,
  ROUTE_ROLES,
  deviceLabel,
  initials,
  hasAnyRole,
  homeFor,
  rerouteAfterRefresh,
  rerouteFor,
  roleLabel,
  triagedByLabel,
  triagedBySelf,
} from './roles';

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
    [['HospitalManager'], '/hospital'],
    [['Admin'], '/ops'],
  ])('%j lands on %s', (roles, path) => {
    expect(homeFor(staff(roles))).toBe(path);
  });

  it('sends a paired display to the display page whatever else it has', () => {
    expect(homeFor({ deviceKind: 'display' })).toBe('/display');
  });

  it('sends a paired staff wall board to the wall page', () => {
    expect(homeFor({ deviceKind: 'wall_board', roles: [] })).toBe('/wall');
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
      expect(rerouteFor('/board/0193-abc?tab=mlc', staff(['DEO']))).toBe('/registration');
      expect(rerouteFor('/no-access', staff(['Doctor']))).toBe('/board');
    });

    it('stays on a screen the new person may use, and on sign-in', () => {
      expect(rerouteFor('/triage', staff(['Nurse']))).toBeNull();
      // ADR 0022: nurses and doctors both triage and both use the board and the patient page.
      expect(rerouteFor('/triage', staff(['Doctor']))).toBeNull();
      expect(rerouteFor('/board', staff(['Nurse']))).toBeNull();
      expect(rerouteFor('/board/0193-abc?tab=mlc', staff(['Nurse']))).toBeNull();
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

    it('moves a person signed in where a TV was paired off the TV screens', () => {
      expect(rerouteAfterRefresh('/wall', null, staff(['Nurse']))).toBe('/triage');
      expect(rerouteAfterRefresh('/display', null, staff(['Doctor']))).toBe('/board');
    });

    it('opens a paired TV on its own screen from sign-in or the start, and leaves it there', () => {
      expect(rerouteAfterRefresh('/signin', null, { deviceKind: 'display', roles: [] })).toBe(
        '/display',
      );
      expect(rerouteAfterRefresh('/', null, { deviceKind: 'wall_board', roles: [] })).toBe('/wall');
      expect(
        rerouteAfterRefresh('/display', null, { deviceKind: 'display', roles: [] }),
      ).toBeNull();
    });

    it('moves a window that became a TV off a staff screen it was left on', () => {
      expect(rerouteAfterRefresh('/triage', 'n1', { deviceKind: 'display', roles: [] })).toBe(
        '/display',
      );
      expect(rerouteAfterRefresh('/board', null, { deviceKind: 'wall_board', roles: [] })).toBe(
        '/wall',
      );
      expect(rerouteAfterRefresh('/wall', null, { deviceKind: 'display', roles: [] })).toBe(
        '/display',
      );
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

  it('an admin is of one hospital or of the whole system', () => {
    expect(roleLabel({ ...staff(['Admin']), central: true })).toBe('System admin');
    expect(roleLabel(staff(['Admin']))).toBe('Hospital admin');
  });

  it('shows an unknown role as it is, and nothing without a session', () => {
    expect(roleLabel(staff(['Janitor']))).toBe('Janitor');
    expect(roleLabel(null)).toBe('');
  });
});

describe('"Triaged by" (ADR 0022)', () => {
  it.each([
    ['Asha R', 'Nurse', 'Triaged by Nurse Asha R'],
    ['Anil K', 'Doctor', 'Triaged by Dr Anil K'],
    // A name that already carries the title is not doubled.
    ['Dr. Anil K', 'Doctor', 'Triaged by Dr. Anil K'],
    ['Dr Anil K', 'Doctor', 'Triaged by Dr Anil K'],
    ['Drishya M', 'Nurse', 'Triaged by Nurse Drishya M'],
    ['Drishya M', 'Doctor', 'Triaged by Dr Drishya M'],
    // Seeded staff are named by role and site (deploy/db/seed/dev-seed.sql): the role is not said twice.
    ['Nurse S01', 'Nurse', 'Triaged by Nurse S01'],
    ['Doctor S01', 'Doctor', 'Triaged by Doctor S01'],
    ['Nursery R', 'Nurse', 'Triaged by Nurse Nursery R'],
  ])('%s as %s reads %s', (name, role, label) => {
    expect(triagedByLabel(name, role)).toBe(label);
  });

  it('names the person signed in, as the doctor when they hold both roles', () => {
    expect(triagedBySelf({ ...staff(['Nurse']), displayName: 'Asha R' })).toBe(
      'Triaged by Nurse Asha R',
    );
    expect(triagedBySelf({ ...staff(['Nurse', 'Doctor']), displayName: 'Anil K' })).toBe(
      'Triaged by Dr Anil K',
    );
  });

  it('says the role when the name is unknown, and nothing before a triage', () => {
    expect(triagedByLabel(null, 'Doctor')).toBe('Triaged by a doctor');
    expect(triagedByLabel(undefined, 'Nurse')).toBe('Triaged by a nurse');
    expect(triagedByLabel('Asha R', null)).toBe('Triaged by Asha R');
    expect(triagedByLabel(null, null)).toBe('');
  });
});

describe("the rail (ADR 0019 §6: only the role's own screens)", () => {
  const rail = (roles: string[]) =>
    RAIL.filter((r) => hasAnyRole(staff(roles), ROUTE_ROLES[r.path])).map((r) => r.label);
  it.each([
    [['DEO'], ['Register', 'Sync', 'Training', 'Data queries', 'Paper forms']],
    [['Nurse'], ['Triage', 'Board', 'Handover', 'Sync', 'Training']],
    [['Doctor'], ['Triage', 'Board', 'Handover', 'Sync', 'Training', 'Timeline', 'Pilot data']],
    [['Admin'], ['Live ops', 'Timeline', 'Setup', 'Pilot data']],
    [['HospitalManager'], ['Hospital', 'Live ops', 'Reports', 'Data queries', 'Paper forms']],
    [['Coordinator'], ['Overview', 'Trial control', 'Site readiness', 'Reports']],
    [['FieldCoordinator'], ['Overview', 'Trial control', 'Site readiness']],
    [['Analyst'], ['Overview', 'Data checks', 'Data freezes', 'Study results']],
    [
      ['Biostatistician'],
      ['Overview', 'Trial control', 'Data checks', 'Data freezes', 'Study results'],
    ],
    [
      ['PI'],
      [
        'Overview',
        'Trial control',
        'Site readiness',
        'Reports',
        'Safety',
        'Rules',
        'Study results',
      ],
    ],
    [[], []],
  ])('%j sees %j', (roles, labels) => expect(rail(roles)).toEqual(labels));

  it('the overview of all hospitals is for the central admin, not for the admin of one', () => {
    const central = { ...staff(['Admin']), central: true };
    expect(hasAnyRole(central, ROUTE_ROLES.overview)).toBe(true);
    expect(rerouteFor('/overview', central)).toBeNull();
    expect(rerouteFor('/overview', staff(['Admin']))).toBe('/ops');
  });
});

describe('device line', () => {
  it.each([
    [{ deviceKind: 'tablet', careAreas: ['triage_desk'] }, 'Triage tablet'],
    [{ deviceKind: 'tablet', careAreas: ['red'] }, 'Red area tablet'],
    [{ deviceKind: 'desk' }, 'Registration desk'],
    [{ deviceKind: 'workstation' }, 'Doctor workstation'],
    [{ deviceKind: 'laptop', roles: ['Doctor'] }, 'Doctor workstation'],
    [{ deviceKind: 'laptop', roles: ['Coordinator'] }, 'Laptop'],
    [{ deviceKind: 'display' }, ''],
    [null, ''],
  ])('%j is "%s"', (s, label) => expect(deviceLabel(s as Session | null)).toBe(label));
});

describe('avatar initials in the header', () => {
  it('skips the "Dr" title', () => {
    expect(initials('Dr Anil K')).toBe('AK');
    expect(initials('Dr. Priya V')).toBe('PV');
    expect(initials('Asha R')).toBe('AR');
  });
});
