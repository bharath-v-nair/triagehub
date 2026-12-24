import type { Schemas } from '../../core/api/api';
import { duration } from '../board/duration';

export type SafetyCase = Schemas['SafetyCase'];
export type CaseDetail = Schemas['SafetyCaseDetail'];
export type Trend = Schemas['SafetyTrend'];
export type Kind = Schemas['SafetyKind'];
export type Status = Schemas['SafetyStatus'];
export type Finding = Schemas['SafetyFinding'];
const DAY = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  day: 'numeric',
  month: 'short',
});
type Note = CaseDetail['notes'][number];

export const KINDS: Readonly<Record<Kind, string>> = {
  red_lowered: 'Red lowered',
  no_reason: 'Lowered, no clear reason',
  under_triage: 'Possible under-triage',
  long_delay: 'Long delay',
  incident: 'Incident',
};

export const STATUS: Readonly<Record<Status, string>> = {
  open: 'Open',
  reviewing: 'In review',
  closed: 'Closed',
};

export const FINDINGS: Readonly<Record<Finding, string>> = {
  care_correct: 'The care was right',
  process: 'A step in the ED went wrong',
  training: 'Staff need training',
  rule: 'A triage rule needs a change',
  system: 'The software or a device failed',
  record_wrong: 'The record is wrong',
};

/** What to ask first; the sign itself proves nothing. */
export const QUESTIONS: Readonly<Record<SafetyCase['sign'], string>> = {
  red_lowered: 'Was a doctor asked, and do the readings support the lower zone?',
  no_reason: 'Why was the zone lowered? Ask the hospital, then write the reason here.',
  rules_disagree:
    'The device had other rules or other data than the server. Which rule version did it use?',
  then_died: 'Were there signs of a more urgent zone at the first triage?',
  green_then_icu: 'Were there signs of a more urgent zone at the first triage?',
  green_then_red: 'Did the patient get worse, or was a sign missed at the first triage?',
  late_doctor: 'Was the ED full, or was this patient not noticed?',
  left_unseen: 'Did anyone look for the patient, and was the wait explained?',
  zone_conflict: 'Did a person look at the patient, and which zone was right?',
  reported: 'What happened, and which control should have stopped it?',
};

const REASONS: Readonly<Record<string, string>> = {
  remeasured_normal: 'measured again, normal',
  normal_for_patient: 'normal for this patient',
  wrong_reading: 'wrong reading',
  doctor_advised: 'a doctor advised it',
  clinical_judgement: 'clinical judgement',
  other: 'other',
};

/** The hazard log's titles (docs/clinical-safety/hazard-log.md), for the people who report an incident. */
export const HAZARDS: readonly (readonly [string, string])[] = [
  ['H1', 'Suggested zone too low'],
  ['H2', 'Missing value treated as normal'],
  ['H3', 'Child judged with adult limits'],
  ['H4', 'Pregnancy red flags missed'],
  ['H5', 'Re-triage not done'],
  ['H6', 'Old data on an offline tablet'],
  ['H7', 'Triage record lost'],
  ['H8', 'Wrong patient (mix-up)'],
  ['H9', 'Same arrival registered twice'],
  ['H10', 'Device and server disagree'],
  ['H11', 'Alert or overdue state not noticed'],
  ['H12', 'Locked out during an emergency'],
  ['H13', "Work under another person's name"],
  ['H14', 'System outage'],
  ['H15', 'Death recorded wrongly'],
  ['H16', 'Too many patients in a high zone'],
  ['H17', 'Rule version in use without approval'],
  ['H18', 'Waiting-room display shows or mixes up tokens'],
  ['H19', 'Work stuck on a device'],
  ['H20', "Written in the wrong patient's record"],
  ['H21', "Earlier visit read as today's"],
  ['H22', 'A correction hides the original'],
  ['H23', 'Old rule version on an offline device'],
  ['H24', 'Missing pulse read as no pulse'],
  ['H25', 'Temperature in the wrong unit'],
  ['H26', 'Area filter hides a patient who gets worse'],
  ['H27', 'Wrong doctor or time on a "seen" entry'],
  ['H28', 'Late "seen" entries change the timings'],
  ['H29', 'Neck injury question left open, read as no'],
  ['H30', 'Wall board read as current when it is not'],
  ['H31', 'Red lowered without a doctor'],
  ['H32', 'Patients who left fill the boards'],
  ['H33', 'Patient still here closed as left'],
];

const ZONE: Readonly<Record<string, string>> = {
  red: 'Red',
  yellow: 'Yellow',
  green: 'Green',
  incomplete: 'not enough data (at least Yellow)',
};
const zone = (z: string | null | undefined): string => ZONE[z ?? ''] ?? 'not known';
const who = (role: string | undefined): string => (role ?? 'person').toLowerCase();

/** The server fills in "other" where a reason is missing, so the missing part is said first. */
function why(f: SafetyCase['facts']): string {
  if (f.missing === 'reason') return 'No reason was given.';
  if (f.missing === 'code') return 'The reason is in the old free text of the record.';
  const reason = REASONS[f.reason ?? ''] ?? f.reason;
  if (!reason) return 'No reason was given.';
  return `Reason: ${reason}${f.missing === 'note' ? ', without the note that it needs' : ''}.`;
}

/** One sentence that says what the records show, and no more than that. */
export function sentence(c: Pick<SafetyCase, 'sign' | 'facts'>): string {
  const f = c.facts;
  const time = duration(f.minutes ?? 0);
  // The wait is measured against the more urgent of the two zones (ADR 0019 §5).
  const urgent =
    f.given === 'red' || (f.given === 'yellow' && (f.target ?? 0) > 10)
      ? zone(f.given)
      : `${zone(f.given)} given, more urgent by the rules`;
  switch (c.sign) {
    case 'red_lowered':
      return `The rules said Red, the ${who(f.role)} gave ${zone(f.given)}. ${why(f)}`;
    case 'no_reason':
      return `The rules said ${zone(f.rules)}, the ${who(f.role)} gave ${zone(f.given)}. ${why(f)}`;
    case 'rules_disagree':
      return `The server's rules said ${zone(f.rules)}. The device said ${zone(f.device)}, and the ${who(f.role)} gave ${zone(f.given)}.`;
    case 'then_died':
      return `First zone ${zone(f.given)}. The patient died in the ED ${time} after arrival.`;
    case 'green_then_icu':
      return `First zone Green. Admitted to intensive care ${time} after arrival.`;
    case 'green_then_red':
      return `First zone Green, then Red ${time} later.`;
    case 'late_doctor':
      return f.seen
        ? `${urgent}. A doctor came after ${time}; the target is ${f.target} min.`
        : `${urgent}. No doctor contact recorded in ${time}; the target is ${f.target} min.`;
    case 'left_unseen':
      return `${urgent}. Left after ${time} without being seen; the target is ${f.target} min.`;
    case 'zone_conflict':
      return `Two devices gave this patient different zones while apart. The board kept ${zone(f.held)}.`;
    case 'reported':
      return `Reported by a reviewer: ${hazard(f.hazard)}.`;
  }
}

export const hazard = (n: string | undefined): string => {
  const title = HAZARDS.find(([id]) => id === n)?.[1];
  return title ? `${n}, ${title.toLowerCase()}` : (n ?? 'no hazard number');
};

/** A token starts again each day, and a sign can be from the day after: so the token always has its own day. */
export const patient = ({ facts }: Pick<SafetyCase, 'facts'>): string | null =>
  facts.token && facts.day
    ? `Token ${facts.token} of ${DAY.format(new Date(`${facts.day}T12:00:00+05:30`))}`
    : null;

export function noteTitle(n: Pick<Note, 'kind' | 'finding'>): string {
  if (n.kind === 'closed') return `Closed: ${FINDINGS[n.finding!].toLowerCase()}`;
  return { comment: 'Comment', reviewing: 'Taken into review', reopened: 'Opened again' }[n.kind];
}

/** Cases for each 100 arrivals; null under 20 arrivals, where one case would look like a wave. */
export const rate = (cases: number, arrivals: number): number | null =>
  arrivals < 20 ? null : Math.round((cases / arrivals) * 1000) / 10;

/** One row for each hospital and one for all; the shade goes from 0 to the highest rate in the table. */
export function trendRows(t: Trend) {
  const sum = (key: 'arrivals' | 'cases') =>
    t.weeks.map((_, i) => t.sites.reduce((n, s) => n + s[key][i], 0));
  const rows = [...t.sites, { code: 'All', arrivals: sum('arrivals'), cases: sum('cases') }].map(
    (s) => ({
      code: s.code,
      cells: t.weeks.map((week, i) => ({
        week,
        cases: s.cases[i],
        arrivals: s.arrivals[i],
        rate: rate(s.cases[i], s.arrivals[i]),
      })),
    }),
  );
  const max = Math.max(1, ...rows.flatMap((r) => r.cells.map((c) => c.rate ?? 0)));
  return rows.map((r) => ({
    ...r,
    cells: r.cells.map((c) => ({ ...c, heat: Math.round(((c.rate ?? 0) / max) * 100) })),
  }));
}
