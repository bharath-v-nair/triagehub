import { label } from '../../core/labels';
import { type Evaluation, evaluate } from '../triage/rule-evaluator';
import { type TriageFinding, inputLabel, triageFindings } from './labels';

/** Why a reading is flagged: outside a Red limit of the rules, a rule alert, or a value the rules could not read. */
export interface ReadingFlag {
  tone: 'abnormal' | 'check';
  /** The flag's word, shown beside the icon (never colour alone). */
  word: string;
  /** The rules' own wording of each limit crossed, e.g. "SpO₂ <95%". */
  reasons: string[];
}
export interface Reading {
  key: string;
  label: string;
  value: string;
  /** "/min", "mmHg", "°F": shown smaller beside the value. */
  unit: string;
  /** A number (or "120/80"), set in the tabular mono face; words stay in the text face. */
  numeric: boolean;
  flag: ReadingFlag | null;
}
export interface ReadingGroup {
  id: 'a' | 'b' | 'c' | 'd' | 'e' | 'pregnancy' | 'injury' | 'other';
  /** A–E for the primary survey; none for the extra groups. */
  letter: string | null;
  title: string;
  items: Reading[];
}
/** Per input key; null when no rule version is at hand, so nothing can be flagged (the view says so). */
export type FlagMap = Map<string, ReadingFlag> | null;

interface RuleLike {
  id?: string;
  zone?: string | null;
}

/** Inputs the rules read to choose the age band or pregnancy limits; never flagged on their own. */
const CONTEXT = ['ageMonths', 'pregnancy', 'sex'] as const;
/** Shown in the header (who, complaint, allergy), so not repeated in the readings. */
const HEADER_ONLY = new Set([
  ...CONTEXT,
  'complaints',
  'otherComplaint',
  'drugAllergy',
  'temperatureUnit',
]);
/** Rule alerts the shared word list does not have yet. */
const ALERT_WORDS: Record<string, string> = {
  alert_grbs_below_70_mg_dl: 'GRBS < 70 mg/dL',
  alert_no_pulse_unresponsive: 'No pulse and unresponsive',
};

/**
 * Flags each reading by the active rule version itself (ADR 0007: one evaluator, the same files the server runs), so
 * the limits are never copied here. A reading is "Abnormal" when a Red rule fires because of it: either it alone (with
 * the patient's age and pregnancy) fires one, or the whole triage fires one that stops firing without it (a limit that
 * needs two inputs, such as SBC with a suspected neck injury). It is "Check" when it raises a rule alert, the rules
 * reject the value, or the evaluator fails on it (fail safe: never shown as normal). A list input (complaints,
 * injuries) is a finding, not a measurement, so it is not flagged here; the rules it fired are listed by the triage.
 */
export function flagReadings(ruleVersion: unknown, inputs: Record<string, unknown>): FlagMap {
  const rules = (ruleVersion as { rules?: RuleLike[] } | null)?.rules;
  if (!Array.isArray(rules)) return null;
  const red = new Set(rules.filter((r) => r.zone === 'red').map((r) => r.id));
  const context: Record<string, unknown> = {};
  for (const k of CONTEXT) if (k in inputs) context[k] = inputs[k];
  const base = evaluate(ruleVersion, context);
  if (base.invalidInputs.includes('ruleVersion')) return null;
  const all = evaluate(ruleVersion, inputs);
  const failed = (e: Evaluation) => e.invalidInputs.includes('ruleVersion');

  const flags = new Map<string, ReadingFlag>();
  for (const [key, value] of Object.entries(inputs)) {
    if (HEADER_ONLY.has(key) || value === null || value === undefined || Array.isArray(value))
      continue;
    const alone = evaluate(ruleVersion, { ...context, [key]: value });
    const without = { ...inputs };
    delete without[key];
    const rest = evaluate(ruleVersion, without);
    const crossed = new Set([
      ...alone.firedRules.filter((id) => red.has(id) && !base.firedRules.includes(id)),
      ...(failed(all) || failed(rest)
        ? []
        : all.firedRules.filter((id) => red.has(id) && !rest.firedRules.includes(id))),
    ]);
    const alerts = alone.alerts.filter((id) => !base.alerts.includes(id));
    if (crossed.size > 0)
      flags.set(key, { tone: 'abnormal', word: 'Abnormal', reasons: [...crossed].map(label) });
    else if (alerts.length > 0)
      flags.set(key, {
        tone: 'check',
        word: 'Check',
        reasons: alerts.map((id) => ALERT_WORDS[id] ?? label(id)),
      });
    // Fail safe: a value the rules cannot read, or one the evaluator failed on, is never shown as normal.
    else if (alone.invalidInputs.includes(key) || failed(alone))
      flags.set(key, { tone: 'check', word: 'Check', reasons: ['Value the rules cannot read'] });
  }
  return flags;
}

const LABELS: Record<string, string> = {
  airway: 'Airway',
  stridor: 'Stridor',
  respiratoryRate: 'RR',
  spo2: 'SpO₂',
  singleBreathCount: 'Single breath count',
  heartRate: 'Pulse',
  noPulse: 'Pulse',
  bp: 'BP',
  systolicBp: 'SBP',
  diastolicBp: 'DBP',
  capillaryRefillSeconds: 'CRT',
  avpu: 'AVPU',
  gcs: 'GCS',
  grbsMgDl: 'GRBS',
  temperatureC: 'Temperature',
  gestationWeeks: 'Gestation',
  fetalHeartRate: 'Fetal heart rate',
};
const UNITS: Record<string, string> = {
  respiratoryRate: '/min',
  spo2: '%',
  heartRate: '/min',
  bp: 'mmHg',
  systolicBp: 'mmHg',
  diastolicBp: 'mmHg',
  capillaryRefillSeconds: 's',
  grbsMgDl: 'mg/dL',
  fetalHeartRate: '/min',
  gestationWeeks: 'weeks',
  burnBsaPercent: '% BSA',
};
const GROUPS: { id: ReadingGroup['id']; letter: string | null; title: string; keys: string[] }[] = [
  { id: 'a', letter: 'A', title: 'Airway', keys: ['airway', 'stridor'] },
  {
    id: 'b',
    letter: 'B',
    title: 'Breathing',
    keys: ['respiratoryRate', 'spo2', 'singleBreathCount'],
  },
  {
    id: 'c',
    letter: 'C',
    title: 'Circulation',
    keys: ['heartRate', 'noPulse', 'bp', 'capillaryRefillSeconds'],
  },
  { id: 'd', letter: 'D', title: 'Disability', keys: ['avpu', 'gcs', 'grbsMgDl'] },
  { id: 'e', letter: 'E', title: 'Exposure', keys: ['temperatureC'] },
  {
    id: 'pregnancy',
    letter: null,
    title: 'Pregnancy',
    keys: ['gestationWeeks', 'gravida', 'parity', 'fetalHeartRate'],
  },
  {
    id: 'injury',
    letter: null,
    title: 'Injury',
    keys: [
      'mechanism',
      'injuries',
      'fallStairs',
      'fallHeightMultiple',
      'burnBsaPercent',
      'cervicalSpine',
      'cervicalSpineInjury',
    ],
  },
];
const GROUPED = new Set(GROUPS.flatMap((g) => g.keys).concat(['systolicBp', 'diastolicBp']));

/** A trauma history in the triage: shows the injury group and starts the assessment as a primary survey. */
export function hasInjury(inputs: Record<string, unknown>): boolean {
  const some = (k: string) => {
    const v = inputs[k];
    return Array.isArray(v) ? v.length > 0 : typeof v === 'number' && v > 0;
  };
  return (
    ['mechanism', 'injuries', 'fallStairs', 'fallHeightMultiple', 'burnBsaPercent'].some(some) ||
    inputs['cervicalSpine'] === 'suspected' ||
    inputs['cervicalSpineInjury'] === true
  );
}

/**
 * A triage's readings grouped as the primary survey, A → E, then pregnancy and injury only when they apply, then
 * anything else the nurse recorded (a value is never hidden). Blank and not-applicable inputs are left out (H24).
 */
export function groupReadings(inputs: Record<string, unknown>, flags: FlagMap): ReadingGroup[] {
  const found = new Map<string, TriageFinding>(triageFindings(inputs).map((f) => [f.key, f]));
  const reading = (key: string, text: string, flag: ReadingFlag | null = null): Reading => {
    // Temperature arrives as "99.1 °F" (in the unit it was entered in, ADR 0019 §9).
    const t = key === 'temperatureC' ? /^(\S+) (°[CF])$/.exec(text) : null;
    const value = t ? t[1]! : text;
    return {
      key,
      label: LABELS[key] ?? inputLabel(key),
      value,
      unit: t ? t[2]! : (UNITS[key] ?? ''),
      numeric: /^\d[\d.]*(\/\d[\d.]*)?$/.test(value),
      flag,
    };
  };
  const one = (key: string): Reading | null => {
    if (key === 'bp') return bloodPressure(found, flags, reading);
    if (key === 'noPulse')
      return found.has(key) ? reading(key, 'No pulse felt', flags?.get(key)) : null;
    const f = found.get(key);
    return f ? reading(key, f.value, flags?.get(key) ?? null) : null;
  };
  const pregnant = inputs['pregnancy'] === 'pregnant';
  const groups: ReadingGroup[] = [];
  for (const g of GROUPS) {
    // A flagged injury value shows even without a trauma history: a recorded value is never hidden.
    if (g.id === 'injury' && !hasInjury(inputs) && !g.keys.some((k) => flags?.has(k))) continue;
    const items = g.keys.map(one).filter((r): r is Reading => r !== null);
    if (g.id === 'pregnancy' && !pregnant && items.length === 0) continue;
    if (items.length > 0 || g.letter) groups.push({ ...g, items });
  }
  const other = [...found.values()]
    .filter((f) => !GROUPED.has(f.key) && !HEADER_ONLY.has(f.key))
    .map((f) => reading(f.key, f.value, flags?.get(f.key) ?? null));
  if (other.length > 0) groups.push({ id: 'other', letter: null, title: 'Other', items: other });
  return groups;
}

/** SBP / DBP as one reading, flagged when either crosses a limit. */
function bloodPressure(
  found: Map<string, TriageFinding>,
  flags: FlagMap,
  reading: (key: string, value: string, flag?: ReadingFlag | null) => Reading,
): Reading | null {
  const s = found.get('systolicBp')?.value;
  const d = found.get('diastolicBp')?.value;
  if (!s && !d) return null;
  const parts = [flags?.get('systolicBp'), flags?.get('diastolicBp')].filter(
    (f): f is ReadingFlag => !!f,
  );
  const flag: ReadingFlag | null =
    parts.length === 0
      ? null
      : {
          tone: parts.some((p) => p.tone === 'abnormal') ? 'abnormal' : 'check',
          word: parts.some((p) => p.tone === 'abnormal') ? 'Abnormal' : 'Check',
          reasons: parts.flatMap((p) => p.reasons),
        };
  if (s && d) return reading('bp', `${s}/${d}`, flag);
  return reading(s ? 'systolicBp' : 'diastolicBp', (s ?? d)!, flag);
}

/** "SpO₂ 90 % · RR 28 /min": an earlier triage in one line, flagged readings first. */
export function readingLine(groups: ReadingGroup[]): Reading[] {
  return groups
    .filter((g) => g.letter)
    .flatMap((g) => g.items)
    .sort((a, b) => Number(!!b.flag) - Number(!!a.flag));
}
