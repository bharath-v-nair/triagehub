import type { Schemas } from '../../core/api/api';

export type Setup = Schemas['Setup'];
export type Person = Schemas['SetupStaff'];
export type Device = Schemas['SetupDevice'];
export type Site = Schemas['SetupSite'];
export type Role = Schemas['SiteRoleName'];

export const HOSPITAL_ROLES: readonly { role: Role; label: string }[] = [
  { role: 'DEO', label: 'Registration (DEO)' },
  { role: 'Nurse', label: 'Triage nurse' },
  { role: 'Doctor', label: 'ED doctor' },
  { role: 'HospitalManager', label: 'Hospital manager' },
];
export const CENTRAL_ROLES: readonly { role: Role; label: string }[] = [
  { role: 'PI', label: 'Principal investigator' },
  { role: 'Coordinator', label: 'Project coordinator' },
  { role: 'FieldCoordinator', label: 'Field coordinator' },
  { role: 'ClinicalArchitect', label: 'Clinical architect' },
  { role: 'Biostatistician', label: 'Biostatistician' },
  { role: 'Analyst', label: 'Analyst' },
  { role: 'Admin', label: 'System admin' },
];
export const roleName = (role: Role): string =>
  [...HOSPITAL_ROLES, ...CENTRAL_ROLES].find((r) => r.role === role)!.label;

/** What stops a person from signing in now, most important first; null when nothing does. */
export function trouble(p: Person): string | null {
  if (!p.isActive) return 'Blocked';
  if (!p.roles.length) return 'No role';
  if (!p.hasPassword) return 'No password';
  if (!p.siteId && !p.hasTotp) return 'No authenticator key';
  return null;
}

/** The server's rule for a user name (SetupEndpoints.UserNamePattern). */
export const goodUserName = (name: string): boolean =>
  name.length >= 3 && name.length <= 40 && /^[a-z0-9]+([.-][a-z0-9]+)*$/.test(name);

export const KINDS: Record<Device['kind'], string> = {
  tablet: 'Triage tablet',
  desk: 'Registration desk',
  workstation: 'Doctor workstation',
  laptop: 'Laptop',
  display: 'Waiting-room display',
  wall_board: 'Staff wall board',
};
/** A TV shows its own code, which the admin types here; other devices get a code from here. */
export const isScreen = (kind: Device['kind']): boolean =>
  kind === 'display' || kind === 'wall_board';

/** Working devices first, then the revoked ones, each by label. */
export const deviceOrder = (devices: readonly Device[]): Device[] =>
  [...devices].sort(
    (a, b) =>
      Number(!!a.revokedAt) - Number(!!b.revokedAt) ||
      a.label.localeCompare(b.label, 'en', { numeric: true }),
  );
