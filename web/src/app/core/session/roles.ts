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
  { roles: ['HospitalManager'], path: '/hospital' },
  { roles: ['Admin'], path: '/ops' },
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
  if (role === 'Admin' && !session?.central) return 'Hospital admin';
  return role ? (ROLE_LABELS[role] ?? role) : '';
}

/**
 * "Triaged by Dr Anil K" / "Triaged by Nurse Asha R" (ADR 0022): a triage's author and the role they triaged in. A name
 * that already starts with "Dr", "Doctor" or "Nurse" (the seeded staff, named by role and site) keeps it; an unknown name
 * still says the role.
 */
export function triagedByLabel(
  name: string | null | undefined,
  role: string | null | undefined,
): string {
  const who = name?.trim();
  if (!who) return role ? `Triaged by a ${role.toLowerCase()}` : '';
  if (role === 'Doctor')
    return /^(dr|doctor)\b/i.test(who) ? `Triaged by ${who}` : `Triaged by Dr ${who}`;
  if (role === 'Nurse')
    return /^nurse\b/i.test(who) ? `Triaged by ${who}` : `Triaged by Nurse ${who}`;
  return `Triaged by ${who}`;
}

/** "Triaged by …" for the person signed in: a staff member who holds both roles triages as the doctor, as the API records it. */
export function triagedBySelf(session: Session | null | undefined): string {
  const role = session?.roles?.includes('Doctor') ? 'Doctor' : 'Nurse';
  return triagedByLabel(session?.displayName, role);
}

/** "Asha R" → "AR", "Dr Anil K" → "AK": the avatar on the header and the lock screen's name cards. */
export function initials(name: string): string {
  return name
    .replace(/^Dr\.?\s+/i, '')
    .split(/\s+/)
    .filter(Boolean)
    .slice(0, 2)
    .map((w) => w[0]!.toUpperCase())
    .join('');
}

/**
 * Roles allowed on each screen route. ADR 0022: roles decide permissions, the device decides nothing; nurses and doctors
 * both triage and both use the board and the patient page (doctor-only actions are gated there and by the API).
 */
export const ROUTE_ROLES = {
  registration: ['DEO'],
  triage: ['Nurse', 'Doctor'],
  board: ['Nurse', 'Doctor'],
  // The shift handover (S23, ADR 0044): the sheet for the next nurse.
  handover: ['Nurse', 'Doctor'],
  // Sync status and conflicts (S19, ADR 0037): everyone whose device keeps work.
  sync: ['DEO', 'Nurse', 'Doctor'],
  // Training mode (S17, ADR 0043): practice patients for those who triage, the connection check for every ED device.
  training: ['Nurse', 'Doctor', 'DEO'],
  // The hospital dashboard (S9, ADR 0039): the manager's own hospital.
  hospital: ['HospitalManager'],
  // The stored reports (S16, ADR 0040): the own hospital's for the manager, all for the study's coordinator and PI.
  reports: ['HospitalManager', 'Coordinator', 'PI'],
  ops: ['Admin', 'HospitalManager'],
  overview: [
    'PI',
    'Coordinator',
    'ClinicalArchitect',
    'Biostatistician',
    'Analyst',
    'FieldCoordinator',
    'CentralAdmin',
  ],
  // Trial control (ADR 0034): the coordinator and the PI change it, the others read it.
  trial: ['PI', 'Coordinator', 'FieldCoordinator', 'Biostatistician'],
  // Site readiness (S17, ADR 0043): the field coordinator and the coordinator record it, the PI reads it.
  readiness: ['FieldCoordinator', 'Coordinator', 'PI'],
  // The rules workbench (ADR 0035): the architect writes, a second architect or the PI signs off.
  rules: ['ClinicalArchitect', 'PI'],
  // The safety review (S13, ADR 0041): cases of all hospitals, without names.
  safety: ['ClinicalArchitect', 'PI'],
  // One visit, event by event, with its audit rows (S10, ADR 0042).
  timeline: ['Doctor', 'Admin', 'ClinicalArchitect'],
  // The audit search beside it (ADR 0046): who did what, over days.
  auditLog: ['Admin', 'ClinicalArchitect'],
  // Users and devices (ADR 0036): all hospitals for the central admin, the own one for a hospital admin (ADR 0049).
  setup: ['Admin'],
  // The data assistant (ADR 0032): de-identified pilot data, one site.
  data: ['Doctor', 'Admin'],
  // Research data (ADR 0033): the analyst's checks and questions, and the site office's answers.
  quality: ['Analyst', 'Biostatistician'],
  freezes: ['Analyst', 'Biostatistician'],
  // Study results (S21): what the analysis of a freeze found.
  results: ['PI', 'Biostatistician', 'Analyst'],
  queries: ['DEO', 'HospitalManager'],
  // The paper forms of the control period (S22, ADR 0045): keyed in at the hospital that wrote them.
  paper: ['DEO', 'HospitalManager'],
} as const satisfies Record<string, readonly string[]>;

/** Device kinds that are a paired TV (no staff sign-in). */
const SCREENS = ['display', 'wall_board'];

export function homeFor(session: Session | null): string {
  if (session?.deviceKind === 'display') return '/display';
  if (session?.deviceKind === 'wall_board') return '/wall';
  if (!session?.staffId) return '/signin';
  const roles = session.roles ?? [];
  return HOME.find((h) => h.roles.some((r) => roles.includes(r)))?.path ?? '/no-access';
}

export function hasAnyRole(session: Session | null, roles: readonly string[]): boolean {
  if (!session?.staffId) return false;
  // 'CentralAdmin' is no role of its own: it is an admin of all hospitals, for screens that show them all.
  return (session.roles ?? []).some(
    (r) =>
      roles.includes(r) || (r === 'Admin' && !!session.central && roles.includes('CentralAdmin')),
  );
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
  // The two TV screens belong to their paired device only: a person signed in where a TV was paired goes home.
  const allowed = roles
    ? hasAnyRole(session, roles)
    : first === 'display'
      ? session?.deviceKind === 'display'
      : first === 'wall'
        ? session?.deviceKind === 'wall_board'
        : first !== 'no-access';
  const home = homeFor(session);
  return allowed || home === `/${first}` ? null : home;
}

/**
 * After the start-up server check: the app first renders from the cached session, so a person who signed in outside this
 * tab (another tab, or the local stack's dev sign-in page) would stay on the cached person's screen or on sign-in. When the
 * server names someone else, go to their home unless the screen on show is theirs; the same person stays put (sign-in
 * may be open on purpose to add a second person).
 */
export function rerouteAfterRefresh(
  url: string,
  cachedStaffId: string | null,
  fresh: Session | null,
): string | null {
  const path = url.split(/[?#]/)[0];
  // A paired TV has no staff member: the server names its kind, so it opens its own screen (the dev start page pairs it),
  // and a window left on a staff screen (a nurse before it became the TV) moves off it.
  if (!fresh?.staffId && SCREENS.includes(fresh?.deviceKind ?? ''))
    return path === '/' || path === '/signin' ? homeFor(fresh) : rerouteFor(url, fresh);
  if (!fresh?.staffId || fresh.staffId === cachedStaffId) return null;
  return path === '/' || path === '/signin' ? homeFor(fresh) : rerouteFor(url, fresh);
}

/** The screens a role may open, in rail order: only its own (ADR 0019 §6). The central admin also sees the overview; ADR 0032 adds the pilot data. */
export const RAIL: readonly {
  path: keyof typeof ROUTE_ROLES;
  label: string;
  icon:
    | 'register'
    | 'activity'
    | 'stethoscope'
    | 'handover'
    | 'gauge'
    | 'chart'
    | 'columns'
    | 'database'
    | 'rules'
    | 'shield'
    | 'paper'
    | 'lock'
    | 'intervals'
    | 'users'
    | 'sync'
    | 'table'
    | 'training'
    | 'check'
    | 'clock'
    | 'keyboard';
}[] = [
  { path: 'registration', label: 'Register', icon: 'register' },
  { path: 'triage', label: 'Triage', icon: 'activity' },
  { path: 'board', label: 'Board', icon: 'stethoscope' },
  { path: 'handover', label: 'Handover', icon: 'handover' },
  { path: 'sync', label: 'Sync', icon: 'sync' },
  { path: 'training', label: 'Training', icon: 'training' },
  { path: 'hospital', label: 'Hospital', icon: 'chart' },
  { path: 'ops', label: 'Live ops', icon: 'gauge' },
  { path: 'overview', label: 'Overview', icon: 'chart' },
  { path: 'trial', label: 'Trial control', icon: 'columns' },
  { path: 'readiness', label: 'Site readiness', icon: 'check' },
  { path: 'reports', label: 'Reports', icon: 'table' },
  { path: 'safety', label: 'Safety', icon: 'shield' },
  { path: 'timeline', label: 'Timeline', icon: 'clock' },
  { path: 'rules', label: 'Rules', icon: 'rules' },
  { path: 'setup', label: 'Setup', icon: 'users' },
  { path: 'data', label: 'Pilot data', icon: 'database' },
  { path: 'quality', label: 'Data checks', icon: 'shield' },
  { path: 'freezes', label: 'Data freezes', icon: 'lock' },
  { path: 'results', label: 'Study results', icon: 'intervals' },
  { path: 'queries', label: 'Data queries', icon: 'paper' },
  { path: 'paper', label: 'Paper forms', icon: 'keyboard' },
];

const AREA: Record<string, string> = {
  red: 'Red area',
  yellow: 'Yellow area',
  green: 'Green area',
};

/** "Triage tablet", "Registration desk", "Doctor workstation": the device line in the top bar and on S1. */
export function deviceLabel(session: Session | null | undefined): string {
  const areas = session?.careAreas ?? [];
  switch (session?.deviceKind) {
    case 'tablet':
      return areas.length === 1 && AREA[areas[0]] ? `${AREA[areas[0]]} tablet` : 'Triage tablet';
    case 'desk':
      return 'Registration desk';
    case 'workstation':
      return 'Doctor workstation';
    case 'laptop':
      return (session?.roles ?? []).includes('Doctor') ? 'Doctor workstation' : 'Laptop';
    default:
      return '';
  }
}
