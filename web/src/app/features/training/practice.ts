import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { Injectable, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import type { Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import type { TriagePatient } from '../triage/triage-form';

export type PracticeCase = Schemas['PracticeCase'];
export type PracticeResult = Schemas['PracticeResult'];
export type NetworkCheck = Schemas['NetworkCheck'];

/** Practice is work: without this header the server ends the session after 15 minutes of it (ADR 0015 B5). */
export const BY_PERSON = { headers: { 'X-User-Activity': '1' } };

/** Why a request failed: only a request that got no answer is the network's fault. */
export function whyNot(err: unknown, offline: string): string {
  if (!(err instanceof HttpErrorResponse) || err.status === 0) return offline;
  if (err.status >= 500) return 'The server had a problem. Try again.';
  return failureText(err).replace(/[^.]$/, '$&.');
}

/** The practice patient as the triage form takes one: age and sex known from the desk, as for most real patients. */
export function asPatient(c: PracticeCase): TriagePatient {
  return {
    arrivalId: `practice-${c.id}`,
    token: c.token,
    stub: false,
    retriage: false,
    fromDesk: true,
    name: 'Practice patient',
    age: String(c.age),
    ageUnit: c.ageUnit,
    sex: c.sex,
  };
}

/**
 * The triage form's save on the training screen (ADR 0043). The form asks for CommandService and gets this one, so a practice
 * triage has no way to the device's store or its queue of unsent work: it goes to the practice endpoint and nowhere else.
 */
@Injectable()
export class PracticeCommands {
  readonly #http = inject(HttpClient);
  readonly caseId = signal<string | null>(null);
  readonly result = signal<PracticeResult | null>(null);

  async send(command: { kind: string; body: unknown }): Promise<void> {
    // A possible-MLC tick is a second command of the form. In practice there is nobody to flag.
    if (command.kind !== 'RecordTriage') return;
    const { inputs, confirmedZone } = command.body as { inputs: unknown; confirmedZone: string };
    try {
      this.result.set(
        await firstValueFrom(
          this.#http.post<PracticeResult>(
            `${API_BASE}/training/practice/${this.caseId()}`,
            { inputs, confirmedZone },
            BY_PERSON,
          ),
        ),
      );
    } catch (err) {
      const why = whyNot(err, 'Practice needs the network: try again.');
      throw new Error(`The answer was not checked. ${why}`, { cause: err });
    }
  }
}

const FIELDS: Record<string, string> = {
  airway: 'Airway',
  stridor: 'Noisy breathing (stridor)',
  respiratoryRate: 'Resp. rate',
  spo2: 'SpO₂',
  heartRate: 'Pulse',
  systolicBp: 'Systolic BP',
  diastolicBp: 'Diastolic BP',
  avpu: 'AVPU',
  gcs: 'GCS',
  cervicalSpine: 'Neck injury',
  cervicalSpineInjury: 'Neck injury',
  pregnancy: 'Pregnancy',
  fetalHeartRate: 'Fetal heart rate',
  temperatureC: 'Temperature',
  ageMonths: 'Age',
  sex: 'Sex',
};
const WORDS: Record<string, string> = {
  no: 'none',
  suspected: 'suspected',
  not_assessed: 'not assessed',
  not_pregnant: 'not pregnant',
  not_applicable: 'not asked',
  true: 'yes',
  false: 'no',
};

function shown(field: string, value: string | null): string {
  if (value === null) return 'nothing';
  if (field === 'temperatureC') {
    const c = Number(value);
    return `${((c * 9) / 5 + 32).toFixed(1)} °F (${c.toFixed(1)} °C)`;
  }
  return WORDS[value] ?? value.replaceAll('_', ' ');
}

/** What was entered differently, in words, one line per field ("Pulse: the patient has 84, you entered 48"). */
export function differenceLines(
  differences: PracticeResult['differences'],
  label: (id: string) => string,
): string[] {
  const lines = differences.map((d) => {
    if (['complaints', 'injuries', 'mechanism'].includes(d.field))
      return d.given
        ? `${label(d.given)}: the patient has this, you did not tick it`
        : `${label(d.entered ?? '')}: you ticked this, the patient does not have it`;
    return `${FIELDS[d.field] ?? d.field}: the patient has ${shown(d.field, d.given)}, you ${d.entered === null ? 'left it empty' : `entered ${shown(d.field, d.entered)}`}`;
  });
  // One tap on the neck answer fills two inputs (one for each rule version): say it once.
  const seen = new Set<string>();
  return lines.filter((line) => {
    const name = line.split(':')[0];
    if (name !== 'Neck injury') return true;
    return !seen.has(name) && !!seen.add(name);
  });
}

export const CHECK_REQUESTS = 20;
const CHECK_GAP_MS = 200;
const CHECK_TIMEOUT_MS = 5_000;

export interface Measured {
  sent: number;
  failed: number;
  p95Ms: number | null;
}

/** The time under which 95% of the answered requests came back (nearest rank). */
export function summarise(times: readonly (number | null)[]): Measured {
  const answered = times.filter((t): t is number => t !== null).sort((a, b) => a - b);
  return {
    sent: times.length,
    failed: times.length - answered.length,
    p95Ms: answered.length ? Math.round(answered[Math.ceil(answered.length * 0.95) - 1]) : null,
  };
}

/** Twenty small requests, one after the other, as this device's own network carries them. `ask` rejects when none came back. */
export async function measure(
  ask: (signal: AbortSignal) => Promise<unknown>,
  progress: (done: number) => void = () => undefined,
  gapMs = CHECK_GAP_MS,
): Promise<Measured> {
  const times: (number | null)[] = [];
  for (let i = 0; i < CHECK_REQUESTS; i++) {
    const start = performance.now();
    try {
      await ask(AbortSignal.timeout(CHECK_TIMEOUT_MS));
      times.push(performance.now() - start);
    } catch {
      times.push(null);
    }
    progress(i + 1);
    await new Promise((resolve) => setTimeout(resolve, gapMs));
  }
  return summarise(times);
}
