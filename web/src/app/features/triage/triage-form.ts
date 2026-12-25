import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LABELS } from '../../core/labels';
import { triagedBySelf } from '../../core/session/roles';
import { LiveConnection } from '../../core/live/live-connection';
import { SessionService } from '../../core/session/session.service';
import { CommandService } from '../../core/sync/command.service';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { Scale } from '../kit/scale';
import { VoiceEntry } from './voice-entry';
import { type VoiceValue, useValue } from './voice-view';
import { Stepper } from '../kit/stepper';
import { TriageConfirm } from './triage-confirm';
import { type TempUnit, checkTemperature, TEMP_RANGE } from './temperature';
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
  CERVICAL_SPINE_ANSWERS,
  blankTriage,
  buildInputs,
  buildTriage,
  complaintGroups,
  confirmedZone,
  isUndecided,
  listHeading,
  pregnancyAsked,
  sectionsMissing,
  LOWERING_REASONS,
  type LoweringReasonCode,
  isLowering,
} from './triage-command';

/** The arrival being triaged; identity is the desk's (B3) or what this tablet knows, never earlier vitals. */
export interface TriagePatient {
  arrivalId: string;
  token: string;
  /** Not known on this tablet: a token-linked stub the server joins to the desk's arrival (ADR 0015 B4). */
  stub: boolean;
  retriage: boolean;
  /** Name, age and sex came from the desk: shown read-only, asked only where the desk left a gap. */
  fromDesk?: boolean;
  name?: string;
  /** From the desk, for the header ("arrived 10:33"), so the nurse can check it is the right patient. */
  arrivedAt?: string | null;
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
  /** The rule version that made the suggestion, frozen with it (a newer version may arrive during the step). */
  rulesNo: number | null;
}

interface RuleInfo {
  zone: string | null;
  effect: string;
  label: string;
  /** The form fields its condition reads (age and sex are branch guards, not findings). */
  fields: Set<string>;
}
export interface Finding {
  zone: string;
  label: string;
}

const ZONES: { value: ConfirmedZone; label: string }[] = [
  { value: 'red', label: 'Red' },
  { value: 'yellow', label: 'Yellow' },
  { value: 'green', label: 'Green' },
];
const RANK: Record<string, number> = { red: 0, yellow: 1, green: 2 };
const SEXES: { value: Sex; label: string }[] = [
  { value: 'male', label: 'Male' },
  { value: 'female', label: 'Female' },
  { value: 'other', label: 'Other' },
  { value: 'unknown', label: 'Not sure' },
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
  cervicalSpine: 'cervical spine',
  pregnancy: 'pregnancy',
  ruleVersion: 'rule version',
  painScore: 'pain score',
};
/** The element to focus for a missing rule input or a form error (B4: focus and name the first one). */
const FIELD_ID: Record<string, string> = {
  ageMonths: 'tf-age',
  age: 'tf-age',
  sex: 'tf-sex',
  airway: 'tf-airway',
  avpuOrGcs: 'tf-avpu',
  pregnancy: 'tf-pregnancy',
  cervicalSpine: 'tf-cervicalSpine',
  temperature: 'tf-temperature',
  zone: 'tf-zone',
  reason: 'tf-reason',
  note: 'tf-note',
  lowerRed: 'tf-zone',
};
const ERROR_TEXT: Record<TriageError, string> = {
  age: 'Enter the age',
  sex: 'Choose the sex',
  temperature: 'Enter the temperature',
  zone: 'Choose the zone',
  reason: 'Choose why the zone is lower',
  note: 'Add a note for this reason',
  lowerRed: 'Only a doctor can lower Red',
};
/** Rule variables that are not a reading on the form, and the field a reading variable sits in. */
const GUARDS = new Set(['ageMonths', 'sex', 'pregnancy', 'temperatureUnit']);
const VAR_FIELD: Record<string, string> = {
  temperatureC: 'temperature',
  stridor: 'airway',
  noPulse: 'heartRate',
};
/** The rule version 2 alert that shows the "No pulse on arrival · doctor now" marker (ADR 0019 §12). */
export const NO_PULSE_ALERT = 'alert_no_pulse_unresponsive';
/** A–E as the patient page groups the readings, then the G.O. lists and the rest. */
const SECTIONS = [
  { id: 'a', letter: 'A', title: 'Airway' },
  { id: 'b', letter: 'B', title: 'Breathing' },
  { id: 'c', letter: 'C', title: 'Circulation' },
  { id: 'd', letter: 'D', title: 'Disability' },
  { id: 'e', letter: 'E', title: 'Exposure' },
  { id: 'inj', letter: '', title: 'Injury' },
  { id: 'cx', letter: '', title: 'Complaints' },
  { id: 'o', letter: '', title: 'Other' },
];
/** A reading's name as on its tile, for the findings in the bar. */
const FIELD_LABEL: Record<string, string> = {
  respiratoryRate: 'Resp. rate',
  spo2: 'SpO₂',
  heartRate: 'Pulse',
  systolicBp: 'Systolic BP',
  diastolicBp: 'Diastolic BP',
  gcs: 'GCS',
  singleBreathCount: 'Breath count',
  grbsMgDl: 'GRBS',
  burnBsaPercent: 'Burns',
  fallStairs: 'Fall, stairs',
  fallHeightMultiple: 'Fall, × height',
  fetalHeartRate: 'Fetal heart rate',
};

function vars(node: unknown, out: Set<string>): Set<string> {
  if (Array.isArray(node)) node.forEach((n) => vars(n, out));
  else if (node && typeof node === 'object')
    for (const [op, arg] of Object.entries(node)) {
      if (op === 'var' && typeof arg === 'string') {
        if (!GUARDS.has(arg)) out.add(VAR_FIELD[arg] ?? arg);
      } else vars(arg, out);
    }
  return out;
}

/**
 * S3 triage form (ADR 0017 §3, LLD §4.2) in direction D (ADR 0019): the G.O. Triage Format in its order and wording,
 * readings as value tiles flagged with the rule they fired. The suggestion is the server's rule version run on this
 * tablet; the nurse confirms it or chooses another zone with a reason; nothing is saved until the confirm-patient step
 * (hazard H8, review S23) is answered yes.
 */
@Component({
  selector: 'th-triage-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet, Icon, ZoneChip, Stepper, Scale, TriageConfirm, VoiceEntry],
  templateUrl: './triage-form.html',
  styleUrl: './triage-form.css',
})
export class TriageForm {
  readonly #commands = inject(CommandService);
  readonly #session = inject(SessionService);
  readonly #live = inject(LiveConnection);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly #injector = inject(Injector);
  readonly patient = input.required<TriagePatient>();
  readonly ruleVersion = input<Record<string, unknown> | null>(null);
  /** The site's default temperature unit (ADR 0019 §9), pre-selected on every new entry. */
  readonly unit = input<TempUnit>('F');
  /** Training mode (ADR 0043): the confirm step says that the patient is not real. */
  readonly practice = input(false);
  readonly saved = output<TriageSaved>();
  /** "Back to list" (portrait, one pane at a time): the screen shows the list again; nothing is saved. */
  readonly closed = output<void>();

  protected readonly sexes = SEXES;
  protected readonly zones = ZONES;
  protected readonly reasons = LOWERING_REASONS;
  protected readonly range = TEMP_RANGE;
  protected readonly zoneWord = zoneWord;
  protected readonly cervicalSpineAnswers = CERVICAL_SPINE_ANSWERS;
  protected readonly noPulseAlert = NO_PULSE_ALERT;
  protected readonly form = signal<Form>(blankTriage());
  protected readonly chosenZone = signal<ConfirmedZone | null>(null);
  /** "Choose another zone" opens the override panel in the decision bar. */
  protected readonly overriding = signal(false);
  protected readonly reason = signal<LoweringReasonCode | null>(null);
  protected readonly note = signal('');
  protected readonly search = signal('');
  protected readonly errors = signal<TriageError[]>([]);
  protected readonly pending = signal<Pending | null>(null);
  protected readonly busy = signal(false);
  protected readonly saveError = signal<string | null>(null);
  /** "Back to list" with readings entered asks first (a glove brush must never drop them silently). */
  protected readonly leaving = signal(false);
  private readonly voice = viewChild(VoiceEntry);
  /** The form as it opened, to tell whether anything was entered since. */
  readonly #opened = signal<Form | null>(null);
  /** Something was entered that is not saved yet. */
  readonly dirty = computed(
    () =>
      this.chosenZone() !== null ||
      this.reason() !== null ||
      this.note() !== '' ||
      !!this.voice()?.holds() ||
      JSON.stringify(this.form()) !== JSON.stringify(this.#opened()),
  );

  protected readonly groups = computed(() => complaintGroups(this.ruleVersion()));
  /** Complaint search: sections and groups with no match are left out; ticked items stay in the chips at the top. */
  protected readonly shownGroups = computed(() => {
    const q = this.search().trim().toLowerCase();
    if (!q) return this.groups();
    return this.groups()
      .map((g) => ({
        ...g,
        sections: g.sections
          .map((sec) => ({
            ...sec,
            items: sec.items.filter((i) => i.label.toLowerCase().includes(q)),
          }))
          .filter((sec) => sec.items.length > 0),
      }))
      .filter((g) => g.sections.length > 0);
  });
  protected readonly evaluation = computed(() => {
    const version = this.ruleVersion();
    return version ? evaluate(version, buildInputs(this.form())) : INCOMPLETE;
  });
  protected readonly zone = computed(() => confirmedZone(this.evaluation(), this.chosenZone()));
  protected readonly rules = computed(() => {
    const list = (this.ruleVersion()?.['rules'] ?? []) as {
      id: string;
      label: string;
      zone?: string;
      effect?: string;
      condition?: unknown;
    }[];
    return new Map<string, RuleInfo>(
      list.map((r) => [
        r.id,
        {
          zone: r.zone ?? null,
          effect: r.effect ?? '',
          label: r.label,
          fields: vars(r.condition, new Set()),
        },
      ]),
    );
  });
  /** The zone rules that fired, most urgent first: the bar lists them and each reading tile shows its own. */
  protected readonly findings = computed(() =>
    this.evaluation()
      .firedRules.map((id) => ({ id, info: this.rules().get(id) }))
      .filter((r) => r.info?.effect === 'zone' && r.info.zone)
      .sort((a, b) => (RANK[a.info!.zone!] ?? 9) - (RANK[b.info!.zone!] ?? 9)),
  );
  protected readonly flags = computed(() => {
    const out = new Map<string, Finding>();
    for (const { id, info } of this.findings())
      for (const field of info!.fields)
        if (!out.has(field)) out.set(field, { zone: info!.zone!, label: this.label(id) });
    return out;
  });
  /** Rule inputs the suggestion is waiting for, as tile keys (for the dashed "needed" tiles). */
  protected readonly missingKeys = computed(() => new Set(this.evaluation().missingInputs));
  protected readonly empty = computed(() =>
    ['airway', 'respiratoryRate', 'heartRate'].every((k) => this.missingKeys().has(k)),
  );
  protected readonly temp = computed(() =>
    checkTemperature(this.form().temperature, this.form().temperatureUnit),
  );
  /** Asked only where the desk left a gap (B3): age missing or under a year (months), sex unknown. */
  protected readonly askAge = computed(() => {
    const p = this.patient();
    return !p.fromDesk || !p.age || p.age === '0';
  });
  protected readonly askSex = computed(() => {
    const p = this.patient();
    return !p.fromDesk || !p.sex || p.sex === 'unknown';
  });
  protected readonly askPregnancy = computed(() => pregnancyAsked(this.form()));
  /** "No pulse" only on a rule version that reads it (v2 on): on v1 it would change nothing and could mislead. */
  protected readonly asksNoPulse = computed(() => {
    const inputs = this.ruleVersion()?.['inputs'];
    return !!inputs && typeof inputs === 'object' && 'noPulse' in inputs;
  });
  protected readonly promptGrbs = computed(() => {
    const f = this.form();
    return (
      f.knownDiabetic ||
      f.complaints.includes('altered_sensorium') ||
      f.complaints.includes('active_seizure')
    );
  });
  /** The form's sections in their order on screen: A–E as on the patient page; "Patient" only when something is asked. */
  protected readonly navSections = computed(() => {
    const patient =
      this.askAge() || this.askSex() || !this.patient().fromDesk || this.askPregnancy();
    return [...(patient ? [{ id: 'id', letter: '', title: 'Patient' }] : []), ...SECTIONS];
  });
  /** The rule version's number, for the confirm step ("Rules v2"); ADR 0019 §7 keeps it off the working screen. */
  protected readonly rulesNo = computed(() => {
    const n = this.ruleVersion()?.['versionNo'];
    return typeof n === 'number' ? n : null;
  });
  /** Who is triaging, as the record will name them ("Triaged by Dr Anil K", ADR 0022). */
  protected readonly triagedBy = computed(() => triagedBySelf(this.#session.session()));
  /** "Needed" marks wait until the nurse has started (or tried to save): a blank form is not an error screen. */
  protected readonly started = computed(() => !this.empty() || this.errors().length > 0);
  protected readonly arrived = computed(() => {
    const at = this.patient().arrivedAt;
    const d = at ? new Date(at) : null;
    return d && !Number.isNaN(d.getTime())
      ? d.toLocaleTimeString('en-GB', {
          hour: '2-digit',
          minute: '2-digit',
          timeZone: 'Asia/Kolkata',
        })
      : '';
  });

  constructor() {
    // A new patient (or a re-triage) always starts from a blank form; only the identity carries over.
    effect(() => {
      const p = this.patient();
      const unit = this.unit();
      untracked(() => {
        const infant = p.fromDesk && p.age === '0';
        const start: Form = {
          ...blankTriage(unit),
          name: p.name ?? '',
          age: infant ? '' : (p.age ?? ''),
          ageUnit: infant ? 'months' : (p.ageUnit ?? 'years'),
          sex: p.sex ?? null,
        };
        this.form.set(start);
        this.#opened.set(start);
        this.leaving.set(false);
        // Focus follows the pane (portrait shows one at a time): the heading names the patient being triaged.
        queueMicrotask(() =>
          this.#host.nativeElement
            .querySelector<HTMLElement>('#tf-title')
            ?.focus({ preventScroll: true }),
        );
        this.chosenZone.set(null);
        this.overriding.set(false);
        this.reason.set(null);
        this.note.set('');
        this.search.set('');
        this.errors.set([]);
        this.pending.set(null);
        this.saveError.set(null);
      });
    });
    // A Nurse's lower zone chosen before the suggestion turned Red is dropped: Red is kept (ADR 0023).
    effect(() => {
      const z = this.chosenZone();
      if (z && this.locked(z)) this.chosenZone.set(null);
    });
    // The unit-slip question comes into view with its answers as soon as it appears.
    effect(() => {
      if (this.temp().kind !== 'slip') return;
      queueMicrotask(() =>
        this.#host.nativeElement.querySelector('.slip')?.scrollIntoView({ block: 'nearest' }),
      );
    });
  }

  protected back(): void {
    if (this.dirty() && !this.leaving()) this.#ask();
    else this.closed.emit();
  }

  /** For the screen, before it opens another patient here: true when nothing would be lost, else the form asks (or just stays, without `ask`). */
  mayLeave(ask = true): boolean {
    // "Is this the right patient?" is open over the form: that question comes first.
    if (this.pending()) return false;
    if (this.dirty() && ask) this.#ask();
    else this.leaving.set(false);
    return !this.dirty();
  }

  protected stay(): void {
    this.leaving.set(false);
    this.#focus('#tf-title');
  }

  /** The question gets the focus on its safe answer, so Enter keeps the readings. */
  #ask(): void {
    this.leaving.set(true);
    this.#focus('#tf-stay');
  }

  #focus(selector: string): void {
    afterNextRender(
      () =>
        this.#host.nativeElement
          .querySelector<HTMLElement>(selector)
          ?.focus({ preventScroll: selector === '#tf-title' }),
      { injector: this.#injector },
    );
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

  protected fromVoice(v: VoiceValue): void {
    this.form.update((f) => useValue(f, v));
  }

  protected undoVoice(before: Partial<Form>): void {
    this.form.update((f) => ({ ...f, ...before }));
  }

  /** Ticking "No pulse" clears any typed pulse, so the record never holds both. */
  protected toggleNoPulse(): void {
    this.form.update((f) => ({
      ...f,
      noPulse: !f.noPulse,
      heartRate: f.noPulse ? f.heartRate : '',
    }));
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

  protected tickedItems(): ComplaintItem[] {
    const f = this.form();
    const all = this.groups().flatMap((g) => g.sections.flatMap((sec) => sec.items));
    const pick = (list: ListInput) => (id: string) =>
      all.find((i) => i.list === list && i.id === id) ?? { id, list, label: this.label(id) };
    return [
      ...f.complaints.map(pick('complaints')),
      ...f.injuries.map(pick('injuries')),
      ...f.mechanism.map(pick('mechanism')),
    ];
  }

  /** A rule or item in the clinician's words (core labels), else the rule version's own label. */
  protected label(id: string): string {
    return LABELS[id] ?? this.ruleLabel(id);
  }

  protected ruleLabel(id: string): string {
    return this.rules().get(id)?.label ?? id;
  }

  /** A section with a rule input still missing, once the nurse has started (the nav marks it). */
  protected sectionNeeded(id: string): boolean {
    return this.started() && this.#neededSections().has(id);
  }

  /** "Not assessed" is an answer, so its section is not marked again (as the bar's "Missing"). */
  readonly #neededSections = computed(() => sectionsMissing(this.#toEnter(this.evaluation())));

  /** "Not assessed" is an answer, not a gap to fill: the bar says so instead of sending the nurse back to it. */
  protected readonly cervicalSpineNotAssessed = computed(
    () => this.form().cervicalSpine === 'not_assessed',
  );

  #toEnter(e: Evaluation): string[] {
    return e.missingInputs.filter(
      (i) => !(i === 'cervicalSpine' && this.cervicalSpineNotAssessed()),
    );
  }

  /** Incomplete with nothing to enter: no Red or Yellow finding, and Green needs a ticked Green item (rules README). */
  protected readonly undecided = computed(
    () =>
      !this.empty() &&
      !this.cervicalSpineNotAssessed() &&
      isUndecided(this.evaluation(), this.#toEnter(this.evaluation())),
  );

  /** Rule inputs left blank under a Red or Yellow suggestion: they change nothing now, but the record should have them. */
  protected readonly notAnswered = computed(() => {
    const e = this.evaluation();
    return e.suggestion === 'incomplete' ? '' : this.missing(e);
  });

  protected missing(e: Evaluation): string {
    return [...this.#toEnter(e), ...e.invalidInputs]
      .map((i) => INPUT_LABEL[i] ?? FIELD_LABEL[i] ?? this.label(i))
      .join(', ');
  }

  protected firstMissing(e: Evaluation): string | null {
    return this.#toEnter(e).find((i) => INPUT_LABEL[i]) ?? null;
  }

  protected inputLabel(id: string): string {
    return INPUT_LABEL[id] ?? id;
  }

  /**
   * A finding in words, the reading first ("Pulse 124 · PR <60 or >100 /min"), so "PR" is never read as per rectum and the
   * nurse sees her own number before the rule; a ticked item says so ("Fever · ticked").
   */
  protected finding(id: string): string {
    const info = this.rules().get(id);
    const f = this.form() as unknown as Record<string, unknown>;
    for (const field of info?.fields ?? []) {
      const v = f[field];
      if (typeof v === 'string' && /^\d/.test(v.trim()))
        return `${FIELD_LABEL[field] ?? this.label(field)} ${v.trim()} · ${this.label(id)}`;
    }
    const items = [...this.form().complaints, ...this.form().injuries, ...this.form().mechanism];
    return items.includes(id) ? `${this.label(id)} · ticked` : this.label(id);
  }

  protected needed(key: string): boolean {
    return this.started() && this.missingKeys().has(key);
  }

  protected readonly listZone = listHeading;

  protected errorWord(e: TriageError): string {
    if (e === 'temperature' && this.temp().kind === 'slip')
      return 'Answer the temperature question';
    return ERROR_TEXT[e];
  }

  protected hasError(e: TriageError): boolean {
    return this.errors().includes(e);
  }

  protected sexLabel(s: Sex | null | undefined): string {
    return s ? SEX_LABEL[s] : '';
  }

  /** "Moving down: under-triage" needs a reason; "Moving up" is one tap. Incomplete counts as Yellow (ADR 0023). */
  protected direction(): 'down' | 'up' | null {
    const s = this.evaluation().suggestion;
    const z = this.chosenZone();
    if (!z || z === s) return null;
    return isLowering(s, z) ? 'down' : 'up';
  }

  /** The triager holds the Doctor role (ADR 0022): only a doctor may lower Red (ADR 0023). */
  protected readonly doctor = computed(() => !!this.#session.session()?.roles?.includes('Doctor'));

  /** A Nurse sees Yellow and Green locked when the suggestion is Red. */
  protected locked(z: ConfirmedZone): boolean {
    return this.evaluation().suggestion === 'red' && z !== 'red' && !this.doctor();
  }

  protected noteRequired(): boolean {
    return !!this.reasons.find((r) => r.code === this.reason())?.noteRequired;
  }

  protected pickZone(z: ConfirmedZone): void {
    if (this.locked(z)) return;
    const s = this.evaluation().suggestion;
    this.chosenZone.set(z === s ? null : z);
    this.errors.update((e) => e.filter((x) => x !== 'zone'));
  }

  protected keepSuggestion(): void {
    this.chosenZone.set(null);
    this.overriding.set(false);
    this.reason.set(null);
    this.note.set('');
    this.errors.set([]);
  }

  /** The unit-slip question: "Yes, 37.4 °C" switches the unit; "Re-enter" clears the value. Nothing is converted. */
  protected answerSlip(other: TempUnit | null): void {
    if (other) this.set('temperatureUnit', other);
    else {
      this.set('temperature', '');
      this.focus('tf-temperature');
    }
  }

  protected jump(id: string): void {
    this.#host.nativeElement
      .querySelector(`#sec-${id}`)
      ?.scrollIntoView({ block: 'start', behavior: 'smooth' });
  }

  protected focus(id: string | null | undefined): void {
    if (!id) return;
    const el = this.#host.nativeElement.querySelector<HTMLElement>(
      `#${FIELD_ID[id] ?? `tf-${id}`}`,
    );
    el?.scrollIntoView({ block: 'center' });
    el?.focus({ preventScroll: true });
  }

  /** Builds the command and opens the confirm-patient step; the only way to a save. */
  protected review(): void {
    const version = this.ruleVersion();
    if (!version || this.busy()) return;
    // A value that was heard but not answered must not be lost quietly: SpO2 88 said, never tapped, never saved.
    if (this.voice()?.holds()) {
      this.voice()!.remind();
      return;
    }
    const p = this.patient();
    const f = this.form();
    const { errors, body } = buildTriage(
      f,
      this.evaluation(),
      {
        zone: this.chosenZone(),
        reasonCode: this.reason(),
        note: this.note(),
        doctor: this.doctor(),
      },
      {
        ruleVersionId: String(version['ruleVersionId']),
        performedAt: new Date().toISOString(),
        stubToken: p.stub ? p.token : null,
        dataAsOf: this.#live.dataAsOf(),
      },
    );
    this.errors.set(errors);
    // B4: take the nurse to the first thing to fix, and name it.
    if (errors.length > 0) queueMicrotask(() => this.focus(errors[0]));
    if (body)
      this.pending.set({
        body,
        identity: { name: f.name, age: f.age, ageUnit: f.ageUnit, sex: f.sex },
        zone: body.confirmedZone,
        raiseMlc: f.possibleMlc && !p.stub,
        rulesNo: this.rulesNo(),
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
    // Kept with the triage: after a person switch on this tablet, the list must still name who saved it (ADR 0022).
    const triagedBy = triagedBySelf(this.#session.session());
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
            triagedBy,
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
