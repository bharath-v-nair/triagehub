import type { TimerState } from '../triage/retriage';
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
  spo2: 'SpO2 %',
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
};
export function inputLabel(key: string): string {
  return (
    INPUT_LABELS[key] ??
    key.replace(/([a-z])([A-Z0-9])/g, '$1 $2').replace(/^./, (c) => c.toUpperCase())
  );
}

const ALERT_REASONS: Record<string, string> = {
  more_urgent: 'rules more urgent than the zone given',
  mismatch: 'rules differ from the zone given',
  stub_unmatched: 'triage on a tablet matched no arrival',
  after_disposition: 'triaged after the disposition',
  stale_rule_version: 'old rule version',
  unknown_rule_version: 'unknown rule version',
};
/** TriageAlert reasons as words; an unknown reason is shown as sent, never dropped. */
export function alertWords(reasons: string[]): string {
  const words = reasons.map((r) => ALERT_REASONS[r] ?? r.replace(/_/g, ' '));
  return words.length > 0 ? words.join(', ') : 'check the latest triage';
}
export const alertText = (reasons: string[]) => `Triage alert: ${alertWords(reasons)}`;

/** "Needs doctor now": the next action in bold, then why (ADR 0019 §2: bold next action first). */
export function needText(n: Need): { next: string; why: string } {
  const r = n.row;
  switch (n.kind) {
    case 'no_signs_of_life':
      return { next: 'Resuscitate or confirm death', why: 'Flagged at the desk' };
    case 'rules':
      return { next: 'Review the zone', why: r.complaint ?? '' };
    case 'alert':
      return { next: 'Check the triage', why: alertWords(r.alertReasons) };
    case 'red':
      return { next: 'See now', why: r.complaint ?? '' };
    case 'unknown_zone':
      return { next: 'Check the zone', why: 'Zone this workstation does not know' };
  }
}

/** "F 40", "M 3", or just the age for another sex value. */
export function sexAge(sex: string | null | undefined, age: number | null | undefined): string {
  const s = { female: 'F', male: 'M' }[sex ?? ''] ?? (sex ? sex[0]!.toUpperCase() : '');
  return [s, age ?? ''].filter((x) => x !== '').join(' ');
}
