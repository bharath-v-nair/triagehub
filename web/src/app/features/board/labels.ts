import type { TimerState } from '../triage/retriage';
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
  temperatureC: 'Temperature °C',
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
export function alertText(reasons: string[]): string {
  const words = reasons.map((r) => ALERT_REASONS[r] ?? r.replace(/_/g, ' '));
  return `Triage alert: ${words.length > 0 ? words.join(', ') : 'check the latest triage'}`;
}
