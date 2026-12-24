import { ANSWERS, answer, label } from '../../core/labels';
import type { TimerState } from '../triage/retriage';
import { showTemperature } from '../triage/temperature';
import { CERVICAL_SPINE_ANSWERS } from '../triage/triage-command';
import type { Need } from './board';
import { DISPOSITIONS } from './doctor-command';

export const TIMER_TEXT: Record<TimerState, string> = {
  critical: 'Critical',
  overdue: 'Overdue',
  due_soon: 'Due soon',
  on_time: 'On time',
};

export function waitText(min: number): string {
  return min < 60 ? `${min} min` : `${Math.floor(min / 60)} h ${min % 60} min`;
}

/** The kit's `data-timer` values. */
export const timerAttr = (t: TimerState) => t.replace('_', '-');

export function dispositionLabel(kind: string | null | undefined): string {
  return DISPOSITIONS.find((d) => d.kind === kind)?.label ?? kind ?? '';
}

/** "spo2" → "SpO2", "systolicBp" → "Systolic BP": labels for triage inputs shown read-only. */
const INPUT_LABELS: Record<string, string> = {
  respiratoryRate: 'RR',
  spo2: 'SpO₂ %',
  heartRate: 'Pulse',
  systolicBp: 'SBP',
  diastolicBp: 'DBP',
  gcs: 'GCS',
  avpu: 'AVPU',
  temperatureC: 'Temperature',
  grbsMgDl: 'GRBS mg/dL',
  painScore: 'Pain score',
  singleBreathCount: 'Single breath count',
  burnBsaPercent: 'Burn % BSA',
  noPulse: 'No pulse felt',
  cervicalSpine: 'Suspected cervical spine injury',
  cervicalSpineInjury: 'Cervical spine injury',
  ageMonths: 'Age',
  fetalHeartRate: 'Fetal heart rate',
  gestationWeeks: 'Gestation',
  fallStairs: 'Fall (stairs)',
  fallHeightMultiple: 'Fall (× patient height)',
  complaints: 'Complaints',
  otherComplaint: 'Other complaint',
  injuries: 'Injuries',
  mechanism: 'Mechanism of injury',
  drugAllergy: 'Drug allergy',
};

/** The unit of each reading, beside its value on the patient page and the timeline. */
export const UNITS: Record<string, string> = {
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

/** Age from the months the form stores: months under 2 years, else whole years. */
function ageText(months: unknown): string {
  return typeof months === 'number'
    ? months < 24
      ? `${months} months`
      : `${Math.floor(months / 12)} y`
    : String(months);
}
export function inputLabel(key: string): string {
  return (
    INPUT_LABELS[key] ??
    key.replace(/([a-z])([A-Z0-9])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase())
  );
}

export interface TriageFinding {
  key: string;
  label: string;
  value: string;
}

/**
 * A triage's inputs as the doctor reads them (ADR 0017 §4): blanks left out; temperature in the unit it was entered in
 * (ADR 0019 §9); "No pulse felt" only when ticked, so a blank is never shown as a finding (H24); the cervical-spine answer
 * in words, without the version 1 tick box the tablet also sends beside it.
 */
export function triageFindings(inputs: Record<string, unknown>): TriageFinding[] {
  return Object.entries(inputs)
    .filter(
      ([k, v]) =>
        k !== 'temperatureUnit' &&
        !(k === 'noPulse' && v !== true) &&
        !(k === 'cervicalSpineInjury' && 'cervicalSpine' in inputs) &&
        v !== null &&
        v !== undefined &&
        v !== '' &&
        !(Array.isArray(v) && v.length === 0),
    )
    .map(([key, v]) => ({
      key,
      label: inputLabel(key),
      value:
        key === 'temperatureC'
          ? showTemperature(v as number, inputs['temperatureUnit'])
          : key === 'ageMonths'
            ? ageText(v)
            : key === 'cervicalSpine'
              ? (CERVICAL_SPINE_ANSWERS.find((a) => a.value === v)?.label ?? answer(key, String(v)))
              : Array.isArray(v)
                ? v.map((x) => label(String(x))).join(', ')
                : typeof v === 'boolean'
                  ? v
                    ? 'Yes'
                    : 'No'
                  : typeof v === 'string' && key in ANSWERS
                    ? answer(key, v)
                    : String(v),
    }));
}

const ALERT_REASONS: Record<string, string> = {
  more_urgent: 'rules more urgent than the zone given',
  mismatch: 'rules differ from the zone given',
  stub_unmatched: 'triage on a tablet matched no arrival',
  zone_conflict: 'two triages written apart gave different zones; see the patient',
  after_disposition: 'triaged after the disposition',
  stale_rule_version: 'old rule version',
  unknown_rule_version: 'unknown rule version',
  red_lowered_without_doctor: 'a nurse lowered Red; a doctor must review',
};
/** TriageAlert reasons as words; an unknown reason is shown as sent, never dropped. */
export function alertWords(reasons: string[]): string {
  const words = reasons.map((r) => ALERT_REASONS[r] ?? label(r).toLowerCase());
  return words.length > 0 ? words.join(', ') : 'check the latest triage';
}
export const alertText = (reasons: string[]) => `Triage alert: ${alertWords(reasons)}`;

/** "Needs doctor now": the next action in bold, then why (ADR 0019 §2: bold next action first). */
export function needText(n: Need): { next: string; why: string } {
  const r = n.row;
  switch (n.kind) {
    case 'no_signs_of_life':
      return { next: 'Resuscitate or confirm death', why: '' };
    case 'rules':
      return { next: 'Review the zone', why: label(r.complaint) };
    case 'alert':
      return { next: 'Check the triage', why: alertWords(r.alertReasons) };
    case 'red':
      return { next: 'See now', why: label(r.complaint) };
    case 'unknown_zone':
      return { next: 'Check the zone', why: 'Zone this workstation does not know' };
  }
}

/** "F 40", "M 3", or just the age for another sex value. */
export function sexAge(sex: string | null | undefined, age: number | null | undefined): string {
  const s = { female: 'F', male: 'M' }[sex ?? ''] ?? (sex ? sex[0]!.toUpperCase() : '');
  return [s, age ?? ''].filter((x) => x !== '').join(' ');
}
