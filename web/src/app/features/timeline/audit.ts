import type { Schemas } from '../../core/api/api';
import { changeText } from './timeline';

export type AuditKind = Schemas['AuditKind'];
export type AuditSearch = Schemas['AuditSearch'];
export type AuditRow = AuditSearch['rows'][number];

export const KINDS: Readonly<Record<AuditKind, string>> = {
  changed: 'Changed a record',
  opened: 'Opened a record',
  searched: 'Searched',
  signed_in: 'Signed in or out',
  refused: 'Sign-in or PIN refused',
  setup: 'Setup, rules, study data',
};

/** The roles that act in the log, by the names that staff use. */
export const ROLES: readonly (readonly [string, string])[] = [
  ['DEO', 'Registration desk'],
  ['Nurse', 'Nurse'],
  ['Doctor', 'Doctor'],
  ['HospitalManager', 'Hospital manager'],
  ['Admin', 'System admin'],
  ['ClinicalArchitect', 'Clinical architect'],
  ['PI', 'Principal investigator'],
  ['Coordinator', 'Trial coordinator'],
  ['FieldCoordinator', 'Field coordinator'],
  ['Biostatistician', 'Biostatistician'],
  ['Analyst', 'Analyst'],
];

/** Actions that say everything without the kind of record. */
const SAID: Readonly<Record<string, string>> = {
  'session.sign_in': 'Signed in',
  'session.sign_out': 'Signed out',
  'session.lock': 'Locked the screen',
  'session.resume': 'Unlocked with the PIN',
  'session.pin_confirmed': 'Confirmed with the PIN',
  'session.pin_failed': 'Wrong PIN',
  'session.sign_in_failed': 'Sign-in refused',
  'patient.search': 'Searched for a patient',
  'patient.exact_lookup': 'Looked up a patient by a number',
  'timeline.search': 'Searched for a visit',
  'audit.search': 'Searched the audit log',
  'device.enrolled': 'Device added',
  'device.revoked': 'Device blocked',
  'device.enrolment_code_created': 'Code for a new device made',
  'device.pairing_bound': 'TV paired',
  'device.care_areas_changed': 'Areas of a device changed',
  'site.changed': 'Hospital changed',
  'rules.publish': 'Rules published',
  'rules.draft_edit': 'Draft rules changed',
  'rules.draft_undo': 'Change of the draft rules undone',
  'rules.draft_expect': 'Expected result of the draft rules changed',
  'research.query.raise': 'Data query asked',
  'research.query.answer': 'Data query answered',
  'staff.created': 'Member of staff added',
  'staff.roles_changed': 'Roles of a member of staff changed',
  'staff.password_reset': 'Password reset',
  'staff.blocked': 'Member of staff blocked',
  'staff.unblocked': 'Member of staff unblocked',
  'staff.totp_enrolled': 'Sign-in code app set up',
  'trial.change_decided': 'Change of a switch date decided',
  'report.opened': 'Report opened',
  'report.forwarded': 'Report sent on',
  'safety.reported': 'Safety incident reported',
  'safety.comment': 'Note on a safety case',
  'safety.reviewing': 'Review of a safety case started',
  'safety.closed': 'Safety case closed',
  'safety.reopened': 'Safety case opened again',
  'paper.form_entered': 'Paper form keyed in',
  'paper.second_entry': 'Paper form keyed in a second time',
  'paper.settled': 'Differences of a paper form settled',
  'paper.same_content': 'Paper form with equal content stopped',
  'handover.approved': 'Shift handover approved',
  'handover.tool_token': 'Read token made for an AI client',
  'research.refresh': 'Study data refreshed',
  'research.freeze.create': 'Data freeze made',
  'research.freeze.download': 'Data freeze downloaded',
};

export const what = (r: AuditRow): string => SAID[r.action] ?? changeText(r);

export const roleName = (role: string | null): string =>
  ROLES.find(([code]) => code === role)?.[1] ?? role ?? '';

export interface Filters {
  from: string;
  to: string;
  site: string;
  kind: string;
  role: string;
}

export const MAX_DAYS = 31;

const DAY = new Intl.DateTimeFormat('en-GB', { timeZone: 'UTC', day: 'numeric', month: 'short' });
export const dayText = (day: string): string => DAY.format(new Date(day));

/** The search in words, so that a list never stands under filters that it does not belong to. */
export function asked(f: Filters, person: string): string {
  return [
    f.from === f.to ? dayText(f.from) : `${dayText(f.from)} to ${dayText(f.to)}`,
    f.kind && KINDS[f.kind as AuditKind],
    person && `name with “${person}”`,
    f.role && roleName(f.role),
    f.site.toUpperCase(),
  ]
    .filter(Boolean)
    .join(', ');
}

/** What is wrong with the days, in words; null when nothing is. */
export function daysProblem(from: string, to: string): string | null {
  if (!from || !to) return 'Give the first and the last day.';
  const days = (Date.parse(to) - Date.parse(from)) / 86_400_000 + 1;
  if (days < 1) return 'The last day is before the first.';
  return days > MAX_DAYS ? `Search at most ${MAX_DAYS} days at a time.` : null;
}
