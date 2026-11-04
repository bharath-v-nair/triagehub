import type { Session } from '../api/api';

/** Where each role lands after sign-in (users-and-screens §1). The first matching rule wins. */
const HOME: readonly { roles: readonly string[]; path: string }[] = [
  { roles: ['Doctor'], path: '/board' },
  { roles: ['Nurse'], path: '/triage' },
  { roles: ['DEO'], path: '/registration' },
  {
    roles: [
      'PI',
      'Coordinator',
      'ClinicalArchitect',
      'Biostatistician',
      'Analyst',
      'FieldCoordinator',
    ],
    path: '/overview',
  },
  { roles: ['Admin', 'HospitalManager'], path: '/ops' },
];

const ROLE_LABELS: Record<string, string> = {
  Nurse: 'Triage nurse',
  Doctor: 'ED doctor',
  DEO: 'DEO',
  HospitalManager: 'Hospital manager',
  Admin: 'System admin',
  PI: 'Principal investigator',
  Coordinator: 'Project coordinator',
  FieldCoordinator: 'Field coordinator',
  ClinicalArchitect: 'Clinical architect',
  Biostatistician: 'Biostatistician',
  Analyst: 'Analyst',
};

/** The first role as the header shows it (mockup shell: "Asha R · Triage nurse"). */
export function roleLabel(session: Session | null | undefined): string {
  const role = session?.roles?.[0];
  return role ? (ROLE_LABELS[role] ?? role) : '';
}

/** Roles allowed on each screen route. */
export const ROUTE_ROLES = {
  registration: ['DEO'],
  triage: ['Nurse'],
  board: ['Doctor'],
  ops: ['Admin', 'HospitalManager'],
  overview: [
    'PI',
    'Coordinator',
    'ClinicalArchitect',
    'Biostatistician',
    'Analyst',
    'FieldCoordinator',
    'Admin',
  ],
} as const satisfies Record<string, readonly string[]>;

export function homeFor(session: Session | null): string {
  if (session?.deviceKind === 'display') return '/display';
  if (!session?.staffId) return '/signin';
  const roles = session.roles ?? [];
  return HOME.find((h) => h.roles.some((r) => roles.includes(r)))?.path ?? '/no-access';
}

export function hasAnyRole(session: Session | null, roles: readonly string[]): boolean {
  return !!session?.staffId && (session.roles ?? []).some((r) => roles.includes(r));
}

/**
 * After a person switch on a shared device (sign-in or resume): the new person's home when the screen on show is not
 * one of theirs, else null (stay). Sign-in and the start page route themselves.
 */
export function rerouteFor(url: string, session: Session | null): string | null {
  const first = url.split(/[?#]/)[0].split('/')[1] ?? '';
  const roles: readonly string[] | undefined = (ROUTE_ROLES as Record<string, readonly string[]>)[
    first
  ];
  const allowed = roles
    ? hasAnyRole(session, roles)
    : first === 'display'
      ? session?.deviceKind === 'display'
      : first !== 'no-access';
  const home = homeFor(session);
  return allowed || home === `/${first}` ? null : home;
}
