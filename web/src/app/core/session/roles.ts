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
