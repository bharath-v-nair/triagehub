import type { Schemas } from '../../core/api/api';
import type { Evaluation } from './rule-evaluator';
import { type TempUnit, checkTemperature } from './temperature';
import { label as codeLabel } from '../../core/labels';

export type Sex = 'male' | 'female' | 'other' | 'unknown';
export type ConfirmedZone = Schemas['RecordTriage']['confirmedZone'];
export type RecordTriage = Schemas['RecordTriage'];
export type TriageError = 'age' | 'sex' | 'temperature' | 'zone' | 'reason' | 'note' | 'lowerRed';

/** Numeric fields as typed; blank = not measured. */
export const VITALS = [
  'respiratoryRate',
  'spo2',
  'heartRate',
  'systolicBp',
  'diastolicBp',
  'gcs',
  'grbsMgDl',
  'painScore',
  'singleBreathCount',
  'fetalHeartRate',
  'burnBsaPercent',
  'fallStairs',
  'fallHeightMultiple',
  'gestationWeeks',
  'gravida',
  'parity',
] as const;
export type Vital = (typeof VITALS)[number];
export type ListInput = 'complaints' | 'injuries' | 'mechanism';
export type CervicalSpine = NonNullable<Schemas['TriageInputs']['cervicalSpine']>;
/** The cervical-spine answers in their order on S3, as the tablet and the patient view word them. */
export const CERVICAL_SPINE_ANSWERS: { value: CervicalSpine; label: string }[] = [
  { value: 'no', label: 'No' },
  { value: 'suspected', label: 'Yes, suspected' },
  { value: 'not_assessed', label: 'Not assessed' },
];

export type TriageForm = Record<Vital, string> & {
  /** G.O. form header. Name is only shown back in the confirm-patient step; it is never sent with the triage. */
  name: string;
  age: string;
  ageUnit: 'years' | 'months';
  sex: Sex | null;
  pregnancy: 'pregnant' | 'not_pregnant' | 'unknown' | null;
  /** The G.O. observation only (ADR 0017): "Noisy breathing / stridor" or "Patent airway". */
  airway: 'stridor' | 'patent' | null;
  avpu: 'alert' | 'voice' | 'pain' | 'unresponsive' | null;
  /** The nurse's explicit "No pulse" finding (rule version 2, ADR 0019 §12); a blank pulse is never read as no pulse (H24). */
  noPulse: boolean;
  /** "Suspected cervical spine injury?" No / Yes, suspected / Not assessed; no default, so a blank is never read as "No". */
  cervicalSpine: CervicalSpine | null;
  knownDiabetic: boolean;
  /** As typed, in `temperatureUnit` (ADR 0019 §9); stored in °C with the unit. */
  temperature: string;
  temperatureUnit: TempUnit;
  temperatureNotMeasured: boolean;
  complaints: string[];
  injuries: string[];
  mechanism: string[];
  otherComplaint: string;
  drugAllergy: string;
  possibleMlc: boolean;
};

/** Every triage and re-triage starts empty: no vitals are carried over (ADR 0017). */
export function blankTriage(unit: TempUnit = 'F'): TriageForm {
  const vitals = Object.fromEntries(VITALS.map((v) => [v, ''])) as Record<Vital, string>;
  return {
    ...vitals,
    name: '',
    age: '',
    ageUnit: 'years',
    sex: null,
    pregnancy: null,
    airway: null,
    avpu: null,
    noPulse: false,
    cervicalSpine: null,
    knownDiabetic: false,
    temperature: '',
    temperatureUnit: unit,
    temperatureNotMeasured: false,
    complaints: [],
    injuries: [],
    mechanism: [],
    otherComplaint: '',
    drugAllergy: '',
    possibleMlc: false,
  };
}

/** Blank or unreadable is null (missing), never 0: a missing value can only make the suggestion incomplete (ADR 0015 B1). */
function num(text: string): number | null {
  // Plain decimals only: "0x10" or "1e2" is not a reading.
  if (!/^\d+(\.\d+)?$/.test(text.trim())) return null;
  return Number(text.trim());
}

export function ageMonths(f: TriageForm): number | null {
  const n = num(f.age);
  if (n === null || n < 0 || !Number.isInteger(n)) return null;
  return f.ageUnit === 'months' ? n : n * 12;
}

/** Women, and sex other / unknown, aged 12–50; also when the age is not known yet (asking is the safe side). */
export function pregnancyAsked(f: TriageForm): boolean {
  const months = ageMonths(f);
  return f.sex !== 'male' && (months === null || (months >= 144 && months < 612));
}

const orNull = (s: string) => (s.trim() === '' ? null : s.trim());

/** °C to 2 decimals, or null while the reading needs a second look (unit slip, out of range): never a guess. */
function temperatureC(f: TriageForm): number | null {
  const t = checkTemperature(f.temperature, f.temperatureUnit);
  return t.kind === 'ok' ? t.celsius : null;
}

/** The rule inputs. Age and sex come from the form header: the server does not add them yet (review S14). */
export function buildInputs(f: TriageForm): Record<string, unknown> {
  const v = Object.fromEntries(VITALS.map((k) => [k, num(f[k])])) as Record<Vital, number | null>;
  const pregnant = pregnancyAsked(f) && f.pregnancy === 'pregnant';
  return {
    ...v,
    ageMonths: ageMonths(f),
    sex: f.sex,
    pregnancy: pregnancyAsked(f) ? f.pregnancy : 'not_applicable',
    gestationWeeks: pregnant ? v.gestationWeeks : null,
    gravida: pregnant ? v.gravida : null,
    parity: pregnant ? v.parity : null,
    fetalHeartRate: pregnant ? v.fetalHeartRate : null,
    airway: f.airway === 'patent' ? 'patent' : null,
    stridor: f.airway === null ? null : f.airway === 'stridor',
    avpu: f.avpu,
    heartRate: f.noPulse ? null : v.heartRate,
    noPulse: f.noPulse,
    cervicalSpine: f.cervicalSpine,
    // Rule version 1's tick box, for a site still on v1 (v2 ignores it): v1 read "not ticked" as no injury.
    cervicalSpineInjury:
      f.cervicalSpine === null || f.cervicalSpine === 'not_assessed'
        ? null
        : f.cervicalSpine === 'suspected',
    singleBreathCount: f.cervicalSpine === 'suspected' ? v.singleBreathCount : null,
    knownDiabetic: f.knownDiabetic,
    temperatureC: f.temperatureNotMeasured ? null : temperatureC(f),
    temperatureUnit: f.temperatureNotMeasured ? null : f.temperatureUnit,
    temperatureNotMeasured: f.temperatureNotMeasured,
    complaints: [...f.complaints],
    injuries: [...f.injuries],
    mechanism: [...f.mechanism],
    otherComplaint: orNull(f.otherComplaint),
    drugAllergy: orNull(f.drugAllergy),
  };
}

/** The suggestion stands unless the nurse chose a zone; an incomplete suggestion has none until she does. */
export function confirmedZone(e: Evaluation, chosen: ConfirmedZone | null): ConfirmedZone | null {
  return chosen ?? (e.suggestion === 'incomplete' ? null : e.suggestion);
}

export type LoweringReasonCode = NonNullable<RecordTriage['overrideReasonCode']>;

/** The lowering reasons (ADR 0023 §4), the same list as the server's. */
export const LOWERING_REASONS: {
  code: LoweringReasonCode;
  label: string;
  noteRequired: boolean;
}[] = [
  { code: 'remeasured_normal', label: 'Re-measured: now normal', noteRequired: false },
  { code: 'normal_for_patient', label: 'Normal for this patient', noteRequired: false },
  { code: 'wrong_reading', label: 'Wrong reading', noteRequired: false },
  { code: 'doctor_advised', label: 'Doctor reviewed and advised', noteRequired: false },
  { code: 'clinical_judgement', label: 'Clinical judgement', noteRequired: true },
  { code: 'other', label: 'Other', noteRequired: true },
];

const URGENCY: Record<string, number> = { green: 0, yellow: 1, incomplete: 1, red: 2 };

/** A less urgent zone than the suggestion; "incomplete" counts as Yellow (ADR 0023 §3). */
export function isLowering(suggestion: string, zone: ConfirmedZone): boolean {
  return URGENCY[zone] < URGENCY[suggestion];
}

export interface Decision {
  zone: ConfirmedZone | null;
  /** Needed only when lowering (ADR 0023). */
  reasonCode: LoweringReasonCode | null;
  note?: string;
  /** The triager holds the Doctor role: only a doctor may lower Red. */
  doctor?: boolean;
}

export function buildTriage(
  f: TriageForm,
  e: Evaluation,
  d: Decision,
  ids: {
    ruleVersionId: string;
    performedAt: string;
    stubToken?: string | null;
    dataAsOf?: string | null;
  },
): { errors: TriageError[]; body: RecordTriage | null } {
  const errors: TriageError[] = [];
  if (ageMonths(f) === null) errors.push('age');
  if (!f.sex) errors.push('sex');
  // "Could not measure" only for an unstable Red patient (ADR 0017).
  const noTemp = f.temperatureNotMeasured ? e.suggestion !== 'red' : temperatureC(f) === null;
  if (noTemp) errors.push('temperature');
  const zone = confirmedZone(e, d.zone);
  if (!zone) errors.push('zone');
  const lowering = zone !== null && isLowering(e.suggestion, zone);
  const note = d.note?.trim() || null;
  if (lowering && e.suggestion === 'red' && !d.doctor) errors.push('lowerRed');
  else if (lowering && !d.reasonCode) errors.push('reason');
  else if (lowering && !note && LOWERING_REASONS.find((r) => r.code === d.reasonCode)?.noteRequired)
    errors.push('note');
  if (errors.length > 0) return { errors, body: null };

  return {
    errors: [],
    body: {
      performedAt: ids.performedAt,
      dataAsOf: ids.dataAsOf ?? null,
      ruleVersionId: ids.ruleVersionId,
      inputs: buildInputs(f) as Schemas['TriageInputs'],
      suggestedZone: e.suggestion,
      firedRules: [...e.firedRules],
      confirmedZone: zone!,
      overrideReasonCode: lowering ? d.reasonCode : null,
      overrideNote: lowering ? note : null,
      stubToken: ids.stubToken ?? null,
    },
  };
}

export interface ComplaintItem {
  id: string;
  label: string;
  list: ListInput;
}
export interface ComplaintGroup {
  title: 'Medical' | 'Trauma';
  sections: { title: string; items: ComplaintItem[] }[];
}

interface RuleLike {
  section?: string;
  label?: string;
  effect?: string;
  condition?: unknown;
}

/** `{"in": ["item", {"var": "complaints"}]}` pairs anywhere in a condition. */
function listItems(node: unknown, out: { list: ListInput; id: string }[]): typeof out {
  if (Array.isArray(node)) node.forEach((n) => listItems(n, out));
  else if (node && typeof node === 'object') {
    for (const [op, arg] of Object.entries(node)) {
      const [item, ref] = Array.isArray(arg) ? arg : [];
      const list = (ref as { var?: unknown } | undefined)?.var;
      if (
        op === 'in' &&
        typeof item === 'string' &&
        (list === 'complaints' || list === 'injuries' || list === 'mechanism')
      ) {
        out.push({ list, id: item });
      } else listItems(arg, out);
    }
  }
  return out;
}

/**
 * The tappable form items, read from the rule version so screen and rules never disagree: Medical (complaints) and
 * Trauma (injuries, mechanism of injury), in the form's order and wording, under the form's section headings.
 */
export function complaintGroups(ruleVersion: unknown): ComplaintGroup[] {
  const rules = (ruleVersion as { rules?: RuleLike[] } | null)?.rules;
  if (!Array.isArray(rules)) return [];
  const groups: ComplaintGroup[] = [
    { title: 'Medical', sections: [] },
    { title: 'Trauma', sections: [] },
  ];
  const seen = new Set<string>();
  for (const rule of rules) {
    if (rule.effect !== 'zone') continue;
    const items = listItems(rule.condition, []);
    for (const { list, id } of items) {
      if (seen.has(`${list}:${id}`)) continue;
      seen.add(`${list}:${id}`);
      const group = groups[list === 'complaints' ? 0 : 1];
      const title = rule.section ?? '';
      let section = group.sections.find((s) => s.title === title);
      if (!section) group.sections.push((section = { title, items: [] }));
      section.items.push({
        id,
        list,
        label: items.length === 1 && rule.label ? rule.label : codeLabel(id),
      });
    }
  }
  return groups.filter((g) => g.sections.length > 0);
}

const LIST_ZONE = /^(RED|YELLOW|GREEN)\s*[—-]\s*(.+)$/;
const sentence = (t: string) => t.charAt(0) + t.slice(1).toLowerCase();

/**
 * A G.O. list title ("RED — B. MEDICAL — FAST TRACK") as the zone and words for its heading ("Red · Medical: fast
 * track"): the form's section letters (A., B., C.) are codes, never shown. A title with no zone gets none (null).
 */
export function listHeading(title: string): { zone: string; label: string } | null {
  const m = LIST_ZONE.exec(title.trim());
  if (!m) return null;
  const parts = m[2]
    .replace(/^[A-Z]\.\s*/, '')
    .split(/\s+[—-]\s+/)
    .map((t, i) => (i === 0 ? sentence(t) : t.toLowerCase()));
  return { zone: m[1].toLowerCase(), label: `${sentence(m[1])} · ${parts.join(': ')}` };
}

/** The form section (nav id) that holds each rule input a suggestion can be missing. */
const SECTION_OF: Record<string, string> = {
  ageMonths: 'id',
  pregnancy: 'id',
  airway: 'a',
  respiratoryRate: 'b',
  spo2: 'b',
  heartRate: 'c',
  systolicBp: 'c',
  diastolicBp: 'c',
  avpuOrGcs: 'd',
  cervicalSpine: 'inj',
  singleBreathCount: 'inj',
};

/** The sections still missing a rule input; an input not mapped marks none rather than a wrong one. */
export function sectionsMissing(inputs: readonly string[]): Set<string> {
  return new Set(inputs.flatMap((i) => (SECTION_OF[i] ? [SECTION_OF[i]] : [])));
}

/**
 * Incomplete with nothing left to enter (`toEnter`) and nothing invalid: no Red or Yellow rule fired, and Green needs a
 * ticked Green item (rules README). Never true for a suggested zone, so it can never hide a missing input.
 */
export function isUndecided(e: Evaluation, toEnter: readonly string[]): boolean {
  return e.suggestion === 'incomplete' && toEnter.length === 0 && e.invalidInputs.length === 0;
}
