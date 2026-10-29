import { NgTemplateOutlet, TitleCasePipe } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
} from '@angular/core';
import { uuidv7 } from '../../core/ids/uuidv7';
import { CommandService } from '../../core/sync/command.service';
import { type Zone, dueAfter } from './retriage';
import { type Evaluation, evaluate } from './rule-evaluator';
import {
  type ComplaintItem,
  type ConfirmedZone,
  type ListInput,
  type RecordTriage,
  type Sex,
  type TriageError,
  type TriageForm as Form,
  type Vital,
  blankTriage,
  buildInputs,
  buildTriage,
  complaintGroups,
  confirmedZone,
  pregnancyAsked,
} from './triage-command';

/** The arrival being triaged; identity is only what this tablet already knows (never earlier vitals). */
export interface TriagePatient {
  arrivalId: string;
  token: string;
  /** Not known on this tablet: a token-linked stub the server joins to the desk's arrival (ADR 0015 B4). */
  stub: boolean;
  retriage: boolean;
  name?: string;
  age?: string;
  ageUnit?: 'years' | 'months';
  sex?: Sex | null;
}

export interface TriageSaved {
  patient: TriagePatient;
  zone: ConfirmedZone;
  /** False when the triage was queued but the possible-MLC flag was not. */
  mlcQueued: boolean;
}

interface Pending {
  body: RecordTriage;
  /** What the confirm-patient step shows and what is stored, frozen when the step opens. */
  identity: { name: string; age: string; ageUnit: 'years' | 'months'; sex: Sex | null };
  zone: ConfirmedZone;
  raiseMlc: boolean;
}

const ZONES: { value: ConfirmedZone; label: string }[] = [
  { value: 'red', label: 'Red' },
  { value: 'yellow', label: 'Yellow' },
  { value: 'green', label: 'Green' },
];
const REASONS = ['Re-measured', 'Known baseline', 'Clinical judgement', 'Other'];
const SEXES: { value: Sex; label: string }[] = [
  { value: 'male', label: 'Male' },
  { value: 'female', label: 'Female' },
  { value: 'other', label: 'Other' },
  { value: 'unknown', label: 'Unknown' },
];
const SEX_LABEL = Object.fromEntries(SEXES.map((s) => [s.value, s.label]));
const INCOMPLETE: Evaluation = {
  suggestion: 'incomplete',
  firedRules: [],
  screenItems: [],
  alerts: [],
  missingInputs: [],
  invalidInputs: [],
};
/** Form wording for the rule inputs a suggestion can be missing. */
const INPUT_LABEL: Record<string, string> = {
  ageMonths: 'age',
  airway: 'airway',
  respiratoryRate: 'resp. rate',
  spo2: 'SpO2',
  heartRate: 'pulse',
  systolicBp: 'systolic BP',
  diastolicBp: 'diastolic BP',
  avpuOrGcs: 'AVPU or GCS',
  singleBreathCount: 'single breath count',
  pregnancy: 'pregnancy',
};

/**
 * S3 triage form (ADR 0017 §3, LLD §4.2): the G.O. Triage Format in its order and wording. The suggestion is the server's
 * rule version run on this tablet; the nurse confirms it or chooses another zone with a reason; nothing is saved until
 * the confirm-patient step (hazard H8, review S23) is answered "Yes, this patient".
 */
@Component({
  selector: 'th-triage-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet, TitleCasePipe],
  templateUrl: './triage-form.html',
  styleUrl: './triage-screen.css',
})
export class TriageForm {
  readonly #commands = inject(CommandService);
  readonly patient = input.required<TriagePatient>();
  readonly ruleVersion = input<Record<string, unknown> | null>(null);
  readonly saved = output<TriageSaved>();

  protected readonly sexes = SEXES;
  protected readonly zones = ZONES;
  protected readonly reasons = REASONS;
  protected readonly form = signal<Form>(blankTriage());
  protected readonly chosenZone = signal<ConfirmedZone | null>(null);
  protected readonly reason = signal('');
  protected readonly note = signal('');
  protected readonly errors = signal<TriageError[]>([]);
  protected readonly pending = signal<Pending | null>(null);
  protected readonly busy = signal(false);
  protected readonly saveError = signal<string | null>(null);

  protected readonly groups = computed(() => complaintGroups(this.ruleVersion()));
  protected readonly evaluation = computed(() => {
    const version = this.ruleVersion();
    return version ? evaluate(version, buildInputs(this.form())) : INCOMPLETE;
  });
  protected readonly zone = computed(() => confirmedZone(this.evaluation(), this.chosenZone()));
  protected readonly labels = computed(() => {
    const rules = (this.ruleVersion()?.['rules'] ?? []) as { id: string; label: string }[];
    return new Map(rules.map((r) => [r.id, r.label]));
  });
  protected readonly askPregnancy = computed(() => pregnancyAsked(this.form()));
  protected readonly promptGrbs = computed(() => {
    const f = this.form();
    return (
      f.knownDiabetic ||
      f.complaints.includes('altered_sensorium') ||
      f.complaints.includes('active_seizure')
    );
  });

  constructor() {
    // A new patient (or a re-triage) always starts from a blank form; only the identity the tablet knows carries over.
    effect(() => {
      const p = this.patient();
      untracked(() => {
        this.form.set({
          ...blankTriage(),
          name: p.name ?? '',
          age: p.age ?? '',
          ageUnit: p.ageUnit ?? 'years',
          sex: p.sex ?? null,
        });
        this.chosenZone.set(null);
        this.reason.set('');
        this.note.set('');
        this.errors.set([]);
        this.pending.set(null);
        this.saveError.set(null);
      });
    });
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected set<K extends keyof Form>(key: K, value: Form[K]): void {
    this.form.update((f) => ({ ...f, [key]: value }));
  }

  protected text(key: Vital): string {
    return this.form()[key];
  }

  protected vital(key: Vital, e: Event): void {
    this.set(key, this.value(e));
  }

  protected toggle(item: ComplaintItem): void {
    this.form.update((f) => {
      const list = f[item.list];
      return {
        ...f,
        [item.list]: list.includes(item.id)
          ? list.filter((x) => x !== item.id)
          : [...list, item.id],
      };
    });
  }

  protected ticked(list: ListInput, id: string): boolean {
    return this.form()[list].includes(id);
  }

  protected tickedItems(): string[] {
    const f = this.form();
    return [...f.complaints, ...f.injuries, ...f.mechanism].map(
      (id) => this.labels().get(id) ?? id,
    );
  }

  protected label(id: string): string {
    return this.labels().get(id) ?? id;
  }

  protected missing(e: Evaluation): string {
    return [...e.missingInputs, ...e.invalidInputs].map((i) => INPUT_LABEL[i] ?? i).join(', ');
  }

  protected hasError(e: TriageError): boolean {
    return this.errors().includes(e);
  }

  protected sexLabel(s: Sex | null): string {
    return s ? SEX_LABEL[s] : '';
  }

  /** Builds the command and opens the confirm-patient step; the only way to a save. */
  protected review(): void {
    const version = this.ruleVersion();
    if (!version || this.busy()) return;
    const reason =
      this.reason() === 'Other'
        ? this.note().trim()
        : [this.reason(), this.note().trim()].filter(Boolean).join(': ');
    const p = this.patient();
    const f = this.form();
    const { errors, body } = buildTriage(
      f,
      this.evaluation(),
      { zone: this.chosenZone(), reason },
      {
        ruleVersionId: String(version['ruleVersionId']),
        performedAt: new Date().toISOString(),
        stubToken: p.stub ? p.token : null,
      },
    );
    this.errors.set(errors);
    if (body)
      this.pending.set({
        body,
        identity: { name: f.name, age: f.age, ageUnit: f.ageUnit, sex: f.sex },
        zone: body.confirmedZone,
        raiseMlc: f.possibleMlc && !p.stub,
      });
  }

  protected wrongPatient(): void {
    // Once "Yes" is being saved, "No" can no longer take it back.
    if (!this.busy()) this.pending.set(null);
  }

  protected async confirm(): Promise<void> {
    const pending = this.pending();
    const version = this.ruleVersion();
    if (!pending || !version || this.busy()) return;
    this.busy.set(true);
    this.saveError.set(null);
    const p = this.patient();
    const zones = [pending.zone, pending.body.suggestedZone];
    const dueAt = dueAfter(pending.body.performedAt, zones, version['retriageMinutes'] as never);
    try {
      await this.#commands.send({
        kind: 'RecordTriage',
        path: '/arrivals/{arrivalId}/triages',
        params: { arrivalId: p.arrivalId },
        body: pending.body,
        arrivalId: p.arrivalId,
        clinical: true,
        apply: async (db) => {
          await db.triages.put({
            triageId: uuidv7(),
            arrivalId: p.arrivalId,
            token: p.token,
            stub: p.stub,
            performedAt: pending.body.performedAt,
            zone: pending.zone satisfies Zone,
            dueAt,
            // Identity only, so a re-triage on this tablet need not ask again. Vitals are never carried over.
            identity: pending.identity,
          });
        },
      });
    } catch (err) {
      this.saveError.set(err instanceof Error ? err.message : 'Not saved.');
      this.busy.set(false);
      return;
    }
    // The triage is queued: nothing below may offer to save it again.
    this.pending.set(null);
    let mlcQueued = !pending.raiseMlc;
    if (pending.raiseMlc) {
      try {
        await this.#commands.send({
          kind: 'RaiseMlc',
          path: '/arrivals/{arrivalId}/mlc',
          params: { arrivalId: p.arrivalId },
          body: { action: 'raised', at: pending.body.performedAt, note: null },
          arrivalId: p.arrivalId,
          clinical: true,
        });
        mlcQueued = true;
      } catch {
        mlcQueued = false;
      }
    }
    this.busy.set(false);
    this.saved.emit({ patient: p, zone: pending.zone, mlcQueued });
  }
}
