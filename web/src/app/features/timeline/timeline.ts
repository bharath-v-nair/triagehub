import type { Schemas } from '../../core/api/api';
import { label } from '../../core/labels';
import { duration } from '../board/duration';
import { UNITS, dispositionLabel, triageFindings } from '../board/labels';

export type Timeline = Schemas['Timeline'];
export type Event = Timeline['events'][number];
export type Change = Timeline['changes'][number];

const TITLES: Readonly<Record<Event['kind'], string>> = {
  arrived: 'Arrived',
  triaged: 'First triage',
  retriaged: 'Re-triage',
  called: 'Called, no answer yet',
  still_here: 'Found: still here',
  doctor_seen: 'Seen by a doctor',
  assessed: "Doctor's assessment written",
  treated: 'Treatment recorded',
  mlc_raised: 'Medico-legal case raised',
  mlc_confirmed: 'Medico-legal case confirmed',
  mlc_cleared: 'Medico-legal case cleared',
  decided: "Doctor's decision",
  left: 'Left the ED',
  conflict: 'Two records did not agree',
  conflict_resolved: 'A person settled it',
};

const REASONS: Readonly<Record<string, string>> = {
  remeasured_normal: 'measured again, normal',
  normal_for_patient: 'normal for this patient',
  wrong_reading: 'wrong reading',
  doctor_advised: 'a doctor advised it',
  clinical_judgement: 'clinical judgement',
  other: 'other',
};

const RECORDS: Readonly<Record<string, string>> = {
  'registration.arrival': 'Visit',
  'triage.triage': 'Triage',
  'triage.arrival_state': 'Board',
  'triage.patient_call': 'Call',
  'triage.doctor_contact': 'Doctor contact',
  'triage.doctor_assessment': 'Assessment',
  'triage.treatment_entry': 'Treatment',
  'triage.mlc_event': 'Medico-legal case',
  'triage.disposition': 'Decision',
  'triage.ed_exit': 'Left the ED',
  'triage.previous_visit': 'Earlier visits',
  'platform.sync_conflict': 'Conflict',
  'integration.ehealth_visit_summary': 'Summary for eHealth',
  'registration.patient': 'Patient record',
  'identity.device_session': 'Session',
  'identity.device': 'Device',
  'identity.device_enrolment': 'Device code',
  'identity.staff': 'Member of staff',
  'identity.staff_role': 'Role',
  'identity.setup': 'Setup',
  'trial.site': 'Hospital',
  'trial.control': 'Trial control',
  'trial.schedule_change': 'Change of a switch date',
  'trial.readiness': 'Readiness',
  'paper.form': 'Paper form',
  'paper.entry': 'Entry of a paper form',
  'reporting.report': 'Report',
  'research.data_query': 'Data query',
  'trial.overview': 'Overview',
  'trial.triager_lowering': 'Lowered zones by triager',
  'rules.draft': 'Draft rules',
  'rules.rule_version': 'Rules',
  'research.finding': 'Data check',
  'research.freeze': 'Data freeze',
  'analytics.research_visit': 'Study data',
  'reporting.safety_case': 'Safety case',
};

const ACTIONS: Readonly<Record<string, string>> = {
  insert: 'added',
  update: 'changed',
  delete: 'removed',
  'record.view': 'opened',
  'timeline.view': 'timeline opened',
  'patient.identity_linked': 'linked to a known patient',
  'patient.identity_unlinked': 'link to a patient undone',
  'sync_conflict.resolved': 'settled',
  'patient.uhid_linked': 'UHID added',
};

/** Field names that do not read as words. */
const FIELDS: Readonly<Record<string, string>> = {
  next_retriage_due_at: 'time of the next re-triage',
};

const RANK: Readonly<Record<string, number>> = { red: 3, yellow: 2, incomplete: 2, green: 1 };
const word = (zone: string | null | undefined): string =>
  zone === 'incomplete' ? 'not enough data (at least Yellow)' : label(zone ?? '');

export function title(e: Event): string {
  if (e.kind === 'decided') return `Doctor's decision: ${dispositionLabel(e.facts.outcome)}`;
  if (e.kind === 'left')
    return e.facts.how === 'lwbs' ? 'Closed: left without being seen' : TITLES.left;
  if (e.facts.conflict === 'stub_merge')
    return e.kind === 'conflict'
      ? 'A triage from a tablet matched no arrival'
      : 'A person linked that triage to this visit';
  if (e.kind === 'conflict_resolved' && e.facts.outcome === 'visit_ended')
    return 'Closed, because the visit ended';
  return e.facts.amended ? `${TITLES[e.kind]}, corrected` : TITLES[e.kind];
}

/** The server stores "other" where a reason is missing, so the missing part is said first. */
function reason(f: Event['facts']): string {
  if (f.missing === 'reason') return 'No reason was given.';
  if (f.missing === 'code') return 'The reason is in the old free text of the record.';
  if (!f.reason) return 'No reason was given.';
  const given = REASONS[f.reason] ?? f.reason;
  return `Reason: ${given}${f.missing === 'note' ? ', without the note that it needs' : ''}.`;
}

/** What a reader must not miss about this event, one short line each. */
export function remarks(e: Event): string[] {
  const f = e.facts;
  const lines: string[] = [];
  if (e.kind === 'triaged' || e.kind === 'retriaged') {
    const [given, rules, server] = [f.zone, f.rules, f.server].map((z) => RANK[z ?? ''] ?? 0);
    if (rules !== given) {
      const why = rules > given ? ` ${reason(f)}` : '';
      lines.push(`The rules said ${word(f.rules)}.${why}`);
    }
    if (server > 0 && server !== rules) lines.push(`The server's rules said ${word(f.server)}.`);
    if (f.flags?.includes('red_lowered_without_doctor'))
      lines.push('Red lowered without a doctor, so the board kept Red.');
  }
  if (e.kind === 'doctor_seen' && f.applied === false)
    lines.push('It breaks a rule, so the board did not use it.');
  if (e.kind === 'conflict' && f.held) lines.push(`The board kept ${word(f.held)}.`);
  if (f.doctor && f.doctor !== e.person) lines.push(`Doctor: ${f.doctor}.`);
  if (f.givenBy && f.givenBy !== e.person) lines.push(`Given by ${f.givenBy}.`);
  const late = minutesLate(e);
  if (late >= LATE)
    lines.push(
      `${f.offline ? 'Written without a connection. ' : ''}The server got it ${duration(late)} later.`,
    );
  return lines;
}

/** Shorter delays are normal typing and sending. */
const LATE = 5;
const minutesLate = (e: Event): number =>
  Math.floor((Date.parse(e.receivedAt) - Date.parse(e.at)) / 60_000);

const found = (e: Event | undefined) =>
  e?.facts.inputs ? triageFindings(e.facts.inputs as Record<string, unknown>) : [];

/** The readings of a triage. What changed since the triage before comes first, with the earlier value. */
export function readings(e: Event, before?: Event) {
  const old = new Map(found(before).map((f) => [f.key, f.value]));
  return found(e)
    .map((f) => {
      const was = old.get(f.key);
      // Some labels name the unit already ("SpO₂ %"), and a temperature carries its own ("99.3 °F").
      const unit = UNITS[f.key] ?? '';
      return {
        ...f,
        unit: f.label.includes(unit) ? '' : unit,
        was: was !== undefined && was !== f.value ? was : null,
      };
    })
    .sort((a, b) => Number(b.was !== null) - Number(a.was !== null));
}

const DAY = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  weekday: 'short',
  day: 'numeric',
  month: 'short',
});

export const by = (x: { role: string | null; person: string | null }): string =>
  [x.person, x.role ? (x.role === 'DEO' ? 'registration desk' : x.role.toLowerCase()) : null]
    .filter(Boolean)
    .join(', ');

/**
 * The events with the time since the one before, said only from 10 minutes: that is where a patient waited.
 * The first event of each new day carries its date, because the times alone do not show that midnight passed.
 */
export function steps(events: readonly Event[]) {
  return events.map((e, i) => {
    const gap = i ? Math.floor((Date.parse(e.at) - Date.parse(events[i - 1].at)) / 60_000) : 0;
    const day = DAY.format(new Date(e.at));
    return {
      ...e,
      gap: gap >= 10 ? duration(gap) : null,
      day: i && day !== DAY.format(new Date(events[i - 1].at)) ? day : null,
      before: events
        .slice(0, i)
        .filter((b) => !!b.facts.inputs)
        .at(-1),
    };
  });
}

export const changeText = (c: Change): string =>
  `${RECORDS[c.entity] ?? c.entity}: ${ACTIONS[c.action] ?? c.action}`;
export const fieldText = (c: Change): string =>
  c.fields.map((f) => FIELDS[f] ?? label(f).toLowerCase()).join(', ');
