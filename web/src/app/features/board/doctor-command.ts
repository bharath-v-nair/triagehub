import type { Schemas } from '../../core/api/api';

export type AssessmentKind = 'trauma' | 'medical';
export type FindingKey = keyof NonNullable<Schemas['RecordAssessment']['findings']>;
export type DispositionKind = Schemas['DispositionKind'];

/** ADR 0017 §4: trauma → primary survey A–E; medical → RS, CVS, CNS, P/A, local examination. */
export const FINDINGS: Record<AssessmentKind, { key: FindingKey; label: string }[]> = {
  trauma: [
    { key: 'a', label: 'A · Airway' },
    { key: 'b', label: 'B · Breathing' },
    { key: 'c', label: 'C · Circulation' },
    { key: 'd', label: 'D · Disability' },
    { key: 'e', label: 'E · Exposure' },
  ],
  medical: [
    { key: 'rs', label: 'RS' },
    { key: 'cvs', label: 'CVS' },
    { key: 'cns', label: 'CNS' },
    { key: 'pa', label: 'P/A' },
    { key: 'local', label: 'Local examination' },
  ],
};

/** Kerala words (ADR 0017 §4), in the order a casualty register lists them. */
export const DISPOSITIONS: { kind: DispositionKind; label: string; death?: true }[] = [
  { kind: 'admitted_ward', label: 'Admitted · ward' },
  { kind: 'admitted_icu', label: 'Admitted · ICU' },
  { kind: 'discharged', label: 'Discharged' },
  { kind: 'referred_higher_centre', label: 'Referred to higher centre' },
  { kind: 'lama_dama', label: 'LAMA / DAMA' },
  { kind: 'absconded', label: 'Absconded' },
  { kind: 'sent_to_op_fast_track', label: 'Sent to OP / fast track' },
  { kind: 'died_in_ed', label: 'Died in ED', death: true },
  { kind: 'brought_dead', label: 'Brought dead', death: true },
];

export interface AssessmentDraft {
  kind: AssessmentKind;
  findings: Partial<Record<FindingKey, { text: string; nad: boolean }>>;
  diagnosis: string;
  /** Required when this corrects an earlier assessment. */
  reason: string;
}

interface Built<B> {
  errors: string[];
  body: B | null;
}
const text = (s: string | undefined) => (s?.trim() ? s.trim() : null);

/** A new assessment, or a correction of the latest one (`supersedesId` + reason; the original is kept). */
export function assessmentBody(
  d: AssessmentDraft,
  supersedes: string | null,
  performedAt: string,
): Built<Schemas['RecordAssessment']> {
  if (supersedes && !d.reason.trim()) return { errors: ['reason'], body: null };
  const findings = Object.fromEntries(
    FINDINGS[d.kind].map(({ key }) => {
      const f = d.findings[key];
      return [key, { text: text(f?.text), nad: !!f?.nad }];
    }),
  );
  return {
    errors: [],
    body: {
      performedAt,
      kind: d.kind,
      findings,
      provisionalDiagnosis: text(d.diagnosis),
      supersedesId: supersedes,
      amendReason: supersedes ? d.reason.trim() : null,
    },
  };
}

export interface TreatmentDraft {
  what: string;
  doseRoute: string;
  /** "HH:MM" today on this workstation; blank = now. */
  time: string;
  reason: string;
}

/**
 * "HH:MM" on this workstation's clock as the most recent such time (just after midnight, 23:50 is last night); a time
 * up to 5 minutes ahead counts as now-ish clock drift and stays today. Blank or unreadable = now.
 */
export function timeToday(hhmm: string, now: number): string {
  const m = /^(\d{1,2}):(\d{2})$/.exec(hhmm.trim());
  const d = new Date(now);
  if (!m || +m[1] > 23 || +m[2] > 59) return d.toISOString();
  d.setHours(+m[1], +m[2], 0, 0);
  if (d.getTime() > now + 5 * 60_000) d.setDate(d.getDate() - 1);
  return d.toISOString();
}

export function treatmentBody(
  d: TreatmentDraft,
  givenBy: string,
  now: number,
): Built<Schemas['RecordTreatment']> {
  if (!d.what.trim()) return { errors: ['what'], body: null };
  return {
    errors: [],
    body: {
      what: d.what.trim(),
      doseRoute: text(d.doseRoute),
      givenAt: timeToday(d.time, now),
      givenBy,
    },
  };
}

export function amendmentBody(
  d: TreatmentDraft,
  givenBy: string,
  now: number,
): Built<Schemas['AmendTreatment']> {
  const t = treatmentBody(d, givenBy, now);
  const errors = [...t.errors, ...(d.reason.trim() ? [] : ['reason'])];
  if (errors.length > 0 || !t.body) return { errors, body: null };
  return { errors: [], body: { ...t.body, reason: d.reason.trim() } };
}

/** Clearing an MLC needs a note (a clear without one changes nothing on the server: fail safe). */
export function mlcBody(
  action: Schemas['RecordMlcEvent']['action'],
  note: string,
  at: string,
): Built<Schemas['RecordMlcEvent']> {
  if (action === 'cleared' && !note.trim()) return { errors: ['note'], body: null };
  return { errors: [], body: { action, at, note: text(note) } };
}
