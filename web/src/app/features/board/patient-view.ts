import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  input,
  signal,
  untracked,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { liveQuery } from 'dexie';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type CommandPath, type PathParams, type Schemas } from '../../core/api/api';
import { LiveConnection } from '../../core/live/live-connection';
import { triagedByLabel } from '../../core/session/roles';
import { SessionService } from '../../core/session/session.service';
import type { OutboxEntry } from '../../core/store/live-db';
import { LiveDb } from '../../core/store/live-db';
import { CommandService } from '../../core/sync/command.service';
import { timerState } from '../triage/retriage';
import {
  type FlagMap,
  type ReadingGroup,
  flagReadings,
  groupReadings,
  hasInjury,
  readingLine,
} from './patient-view.vitals';
import {
  type AssessmentDraft,
  type AssessmentKind,
  type DispositionKind,
  FINDINGS,
  type FindingKey,
  type TreatmentDraft,
  amendmentBody,
  assessmentBody,
  mlcBody,
  timeToday,
  treatmentBody,
} from './doctor-command';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { LabelPipe } from '../../core/label.pipe';
import { label } from '../../core/labels';
import { initials, moreUrgentRules, nurseLoweredRed } from './board';
import { LOWERING_REASONS } from '../triage/triage-command';
import { DoctorNames } from './doctor-names';
import {
  TIMER_TEXT,
  type TriageFinding,
  dispositionLabel,
  timerAttr,
  triageFindings,
} from './labels';
import { WaitCell } from './wait-cell';
import { PatientDisposition } from './patient-view.disposition';
import { PatientLeftEd } from './patient-view.left-ed';
import { PatientCall } from './patient-view.call';
import { decisionOf } from './board';
import { type EarlierTriage, PatientReadings } from './patient-view.readings';

type Detail = Schemas['ArrivalDetail'];
/** As the triage screen keeps it in the live store's meta table. */
const RULE_KEY = 'activeRuleVersionId';
const MLC_WORDS: Record<string, string> = {
  raised: 'Possible MLC raised',
  confirmed: 'MLC confirmed',
  cleared: 'MLC cleared',
};
/** "hh:mm", 24-hour; blank counts as now when `blankOk`. */
const isClock = (v: string, blankOk = false) =>
  (blankOk && !v.trim()) || /^([01]?\d|2[0-3]):[0-5]\d$/.test(v.trim());
interface Visits {
  items?: Schemas['PreviousVisit'][];
  ehealthLink?: string | null;
}
type LoadState = 'loading' | 'ok' | 'offline' | 'error' | 'notfound';

const blankAssessment = (kind: AssessmentKind = 'medical'): AssessmentDraft => ({
  kind,
  findings: {},
  diagnosis: '',
  reason: '',
});
const blankTreatment = (): TreatmentDraft => ({ what: '', doseRoute: '', time: '', reason: '' });

/**
 * S5 full patient view (ADR 0017 §4), sized for 1536×864 and 1280×720. Reads `GET /arrivals/{id}` and previous visits;
 * every write is a signed command through the outbox, shown here as "not sent yet" until the server has it.
 */
@Component({
  selector: 'th-patient-view',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [
    RouterLink,
    LabelPipe,
    Icon,
    ZoneChip,
    WaitCell,
    PatientReadings,
    PatientDisposition,
    PatientLeftEd,
    PatientCall,
  ],
  templateUrl: './patient-view.html',
  styleUrl: './patient-view.css',
})
export class PatientView {
  readonly arrivalId = input.required<string>();
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly #commands = inject(CommandService);
  readonly #live = inject(LiveConnection);
  readonly #session = inject(SessionService);
  protected readonly staffId = this.#session.staffId;
  /**
   * Doctor-only actions (assessment and diagnosis, MLC confirm or clear, disposition and death) show for the Doctor
   * role only; anyone else sees them read-only. The server enforces the same rule; this only matches it.
   */
  protected readonly isDoctor = computed(
    () => this.#session.session()?.roles?.includes('Doctor') ?? false,
  );
  /** Left ED is recorded by a nurse or a doctor (ADR 0025); the server enforces the same rule. */
  protected readonly canRecordLeftEd = computed(() =>
    (this.#session.session()?.roles ?? []).some((r) => r === 'Nurse' || r === 'Doctor'),
  );
  readonly #doctors = inject(DoctorNames);

  protected readonly now = signal(Date.now());
  protected readonly detail = signal<Detail | null>(null);
  protected readonly visits = signal<Visits | null>(null);
  protected readonly state = signal<LoadState>('loading');
  protected readonly visitsState = signal<LoadState>('loading');
  protected readonly outbox = signal<OutboxEntry[]>([]);
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  protected readonly assessment = signal<AssessmentDraft | null>(null);
  protected readonly assessmentErrors = signal<string[]>([]);
  protected readonly treatment = signal<TreatmentDraft>(blankTreatment());
  protected readonly amending = signal<string | null>(null);
  protected readonly amendment = signal<TreatmentDraft>(blankTreatment());
  protected readonly treatmentErrors = signal<string[]>([]);
  protected readonly amendErrors = signal<string[]>([]);
  protected readonly mlcNote = signal('');
  protected readonly mlcErrors = signal<string[]>([]);
  /** The active rule version: the same limits the triage used flag abnormal readings. */
  protected readonly ruleVersion = signal<unknown>(null);
  /** A nurse records "Doctor seen" for a named doctor (ADR 0020 §3). */
  protected readonly seenOpen = signal(false);
  protected readonly seenDoctor = signal<string | null>(null);
  protected readonly seenTime = signal('');
  protected readonly seenErrors = signal<string[]>([]);
  protected readonly onShift = signal<{ staffId: string; displayName: string }[] | null>(null);

  protected readonly findings = FINDINGS;
  protected readonly timerText = TIMER_TEXT;
  protected readonly timerAttr = timerAttr;
  protected readonly dispositionLabel = dispositionLabel;
  protected readonly zoneWord = zoneWord;
  protected readonly nurseLoweredRed = nurseLoweredRed;
  /** What a nurse chose when they lowered Red, the reason in words, and that Red is kept (ADR 0023). */
  protected loweredText(t: Schemas['Triage']): string {
    const reason = LOWERING_REASONS.find((r) => r.code === t.overrideReasonCode)?.label;
    const why = reason ? ` · reason: ${reason.toLowerCase()}` : '';
    return `Nurse chose ${zoneWord(nurseLoweredRed(t))}${why} · kept Red: only a doctor can lower Red`;
  }

  /** The triage's checks; a lowered Red has its own line above, so it is not said twice. */
  protected checks(t: Schemas['Triage']): string[] {
    return (t.validationFlags ?? []).filter((f) => f !== 'red_lowered_without_doctor');
  }
  protected readonly initials = initials;

  protected readonly triages = computed(() =>
    [...(this.detail()?.triages ?? [])].sort((a, b) =>
      (b.performedAt ?? '').localeCompare(a.performedAt ?? ''),
    ),
  );
  protected readonly latestTriage = computed(() => this.triages()[0] ?? null);
  /** The latest triage as the primary survey, A → E, flagged by the rule version (null flags: no rule version). */
  protected readonly flags = computed<FlagMap>(() => {
    const t = this.latestTriage();
    return t ? flagReadings(this.ruleVersion(), this.#inputsOf(t)) : null;
  });
  protected readonly readings = computed<ReadingGroup[]>(() => {
    const t = this.latestTriage();
    return t ? groupReadings(this.#inputsOf(t), this.flags()) : [];
  });
  /** Under 2 years the age reads in months, from the triage (the patient record keeps whole years). */
  protected readonly ageText = computed(() => {
    const years = this.detail()?.patient?.ageYears;
    const months = this.latestTriage()?.inputs?.ageMonths;
    if (typeof months === 'number' && months < 24) return `${months} months`;
    return years === null || years === undefined ? '' : `${years} y`;
  });
  protected readonly gestation = computed(() => {
    const w = this.latestTriage()?.inputs?.gestationWeeks;
    return typeof w === 'number' ? ` · ${w} weeks` : '';
  });
  protected readonly latestAssessment = computed(
    () => this.detail()?.assessments?.find((a) => !a.superseded) ?? null,
  );
  protected readonly olderAssessments = computed(() =>
    (this.detail()?.assessments ?? []).filter((a) => a !== this.latestAssessment()),
  );
  protected readonly treatments = computed(() =>
    [...(this.detail()?.treatments ?? [])].sort((a, b) =>
      (a.givenAt ?? '').localeCompare(b.givenAt ?? ''),
    ),
  );
  protected readonly retriage = computed(() => {
    const due = this.detail()?.nextRetriageDueAt;
    return due && this.detail()?.status !== 'closed' ? timerState(due, this.now()) : null;
  });
  /** The wait for a doctor as the board shows it: against the rules' zone when the latest triage says more urgent. */
  protected readonly wait = computed(() => {
    const d = this.detail();
    const at = Date.parse(d?.arrivedAt ?? '');
    const latest = this.triages()[0];
    const zone = d?.currentZone ?? null;
    return {
      zone,
      rulesZone: latest?.moreUrgent ? moreUrgentRules(zone, latest.serverZone) : null,
      // A nurse lowered Red (ADR 0023): the board zone stays Red, so show what the nurse chose against it.
      nurseZone: latest ? nurseLoweredRed(latest) : null,
      waitingMin: Number.isNaN(at) ? 0 : Math.max(0, Math.floor((this.now() - at) / 60_000)),
      seen:
        !!d?.firstDoctorAt ||
        !!d?.responsibleDoctorId ||
        d?.status === 'in_treatment' ||
        d?.status === 'decided',
      noSignsOfLife: d?.status === 'awaiting_death_confirmation',
    };
  });
  protected readonly withName = computed(
    () => this.#doctors.name(this.detail()?.responsibleDoctorId) ?? 'a doctor',
  );
  protected readonly nowIso = computed(() => new Date(this.now()).toISOString());
  /** As the board's main complaint (server rule): the nurse's free text, then every complaint ticked on the form. */
  protected readonly complaint = computed(() => {
    const i = (this.triages()[0]?.inputs ?? {}) as {
      otherComplaint?: unknown;
      complaints?: unknown;
    };
    const other = typeof i.otherComplaint === 'string' ? i.otherComplaint.trim() : '';
    const ticked = Array.isArray(i.complaints)
      ? i.complaints.filter((c): c is string => typeof c === 'string').map(label)
      : [];
    return [other, ...ticked].filter(Boolean).join(' · ');
  });
  /** The allergen the nurse wrote at triage, shown with the allergy flag. */
  protected readonly allergen = computed(() => {
    const a = (this.triages().find((t) => typeof t.inputs?.drugAllergy === 'string')?.inputs ?? {})
      .drugAllergy;
    return typeof a === 'string' ? a.trim() : '';
  });
  /** This arrival's commands the server has not stored yet, and those it refused or kept as conflicts. */
  protected readonly unsent = computed(() => this.outbox().filter((e) => e.status === 'pending'));
  protected readonly problems = computed(() =>
    this.outbox().filter((e) => e.status === 'conflict' || e.status === 'rejected'),
  );
  protected readonly seenQueued = computed(() =>
    this.outbox().some((e) => e.kind === 'RecordSeen' && e.status !== 'rejected'),
  );
  protected readonly dispositionQueued = computed(
    () =>
      this.outbox().find((e) => e.kind === 'RecordDisposition' && e.status !== 'rejected') ?? null,
  );
  protected readonly queuedDisposition = computed(() => {
    const q = this.dispositionQueued();
    const kind = (q?.body as { kind?: string } | undefined)?.kind;
    return q && kind ? { kind, pending: q.status === 'pending' } : null;
  });
  /** Set while a disposition is being queued: a second click before the outbox reports it must not queue another. */
  readonly #dispositionSending = signal(false);
  /**
   * The doctor's decision is recorded, queued or being queued (ADR 0025): no second disposition, no "taking" the patient.
   * Care goes on (a boarder waits for a bed): treatment, assessment and MLC stay open until Left ED.
   */
  protected readonly decided = computed(
    () =>
      !!this.detail()?.disposition ||
      this.detail()?.status === 'decided' ||
      this.detail()?.status === 'closed' ||
      !!this.dispositionQueued() ||
      this.#dispositionSending(),
  );
  protected readonly leftEdQueued = computed(
    // Pending or stored only: a conflict (no decision on the server yet) leaves the button, and the patient on the boards.
    () =>
      this.outbox().find(
        (e) => e.kind === 'RecordLeftEd' && (e.status === 'pending' || e.status === 'synced'),
      ) ?? null,
  );
  /** Set while Left ED is being queued: a second click before the outbox reports it must not queue another. */
  readonly #leftEdSending = signal(false);
  /** Calls queued here that the server does not have yet (ADR 0026). */
  protected readonly callsPending = computed(
    () =>
      this.outbox().filter(
        (e) =>
          e.kind === 'RecordCall' &&
          e.status === 'pending' &&
          (e.body as { action?: string } | undefined)?.action === 'called',
      ).length,
  );
  /** Left without being seen confirmed here: pending or stored (a refusal leaves the prompt). */
  protected readonly lwbsQueued = computed(
    () =>
      this.outbox().find(
        (e) => e.kind === 'RecordLwbs' && (e.status === 'pending' || e.status === 'synced'),
      ) ?? null,
  );
  readonly #lwbsSending = signal(false);
  /** Closed as left without being seen (ADR 0026): no decision, so no Left ED panel. */
  protected readonly lwbs = computed(
    () => this.detail()?.leftEdKind === 'lwbs' || !!this.lwbsQueued() || this.#lwbsSending(),
  );
  /**
   * The patient has left the ED (ADR 0025): the server says closed or gives a Left ED time, or this workstation queued
   * it. Absconded is decision and Left ED at once. Only then does the record become read-only.
   */
  protected readonly closed = computed(
    () =>
      this.detail()?.status === 'closed' ||
      !!this.detail()?.leftEdAt ||
      !!this.leftEdQueued() ||
      this.#leftEdSending() ||
      this.lwbs() ||
      this.#decisionKind() === 'absconded',
  );
  readonly #decisionKind = computed(
    () =>
      this.detail()?.disposition ??
      (this.dispositionQueued()?.body as { kind?: string } | undefined)?.kind ??
      null,
  );
  /** The decision as the Left ED panel shows it: the server's, else the one queued here (time unknown until sent). */
  protected readonly decision = computed(() => {
    const kind = this.#decisionKind();
    if (!kind && !this.decided()) return null;
    const at =
      this.detail()?.decidedAt ??
      (this.dispositionQueued()?.body as { performedAt?: string } | undefined)?.performedAt ??
      '';
    return decisionOf(kind ?? '', at);
  });

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), 15_000);
    let sub: { unsubscribe(): void } | undefined;
    let pendingIds = new Set<string>();
    effect(() => {
      const id = this.arrivalId();
      untracked(() => {
        sub?.unsubscribe();
        this.#resetDrafts();
        void this.load();
        sub = liveQuery(() => this.#db.outbox.where('arrivalId').equals(id).toArray()).subscribe(
          (rows) => {
            this.outbox.set(rows);
            if (rows.some((r) => r.kind === 'RecordDisposition'))
              this.#dispositionSending.set(false);
            if (rows.some((r) => r.kind === 'RecordLeftEd' && r.status === 'pending'))
              this.#leftEdSending.set(false);
            if (rows.some((r) => r.kind === 'RecordLwbs' && r.status === 'pending'))
              this.#lwbsSending.set(false);
            const now = new Set(rows.filter((r) => r.status === 'pending').map((r) => r.id));
            // A command just reached the server: show the server's copy.
            if ([...pendingIds].some((p) => !now.has(p))) void this.load();
            pendingIds = now;
          },
        );
      });
    });
    const unlisten = this.#live.listen((name, payload) => {
      const c = payload as Schemas['Change'] | undefined;
      const id = (c?.data as { arrivalId?: string } | null)?.arrivalId ?? c?.entityId;
      if (name === 'change' && id === this.arrivalId()) void this.load();
    });
    void this.#loadRules();
    destroy.onDestroy(() => {
      clearInterval(tick);
      sub?.unsubscribe();
      unlisten();
    });
  }

  #loads = 0;

  /** Another patient on the same view: nothing typed for the last one may carry over (wrong-patient entry). */
  #resetDrafts(): void {
    this.detail.set(null);
    this.state.set('loading');
    this.error.set(null);
    this.assessment.set(null);
    this.assessmentErrors.set([]);
    this.treatment.set(blankTreatment());
    this.treatmentErrors.set([]);
    this.amending.set(null);
    this.amendErrors.set([]);
    this.mlcNote.set('');
    this.mlcErrors.set([]);
    this.#dispositionSending.set(false);
    this.#leftEdSending.set(false);
    this.#lwbsSending.set(false);
    this.seenOpen.set(false);
    this.seenDoctor.set(null);
    this.seenTime.set('');
    this.seenErrors.set([]);
  }

  /** Overlapping loads (hub change, outbox drain): only the latest one's answer is shown. */
  async load(): Promise<void> {
    const seq = ++this.#loads;
    const id = encodeURIComponent(this.arrivalId());
    const [detail, visits] = await Promise.allSettled([
      firstValueFrom(this.#http.get<Detail>(`${API_BASE}/arrivals/${id}`)),
      firstValueFrom(this.#http.get<Visits>(`${API_BASE}/arrivals/${id}/previous-visits`)),
    ]);
    if (seq !== this.#loads) return;
    if (detail.status === 'fulfilled') {
      this.detail.set(detail.value);
      this.state.set('ok');
    } else this.state.set(this.#stateOf(detail.reason));
    if (visits.status === 'fulfilled') {
      this.visits.set(visits.value);
      this.visitsState.set('ok');
    } else this.visitsState.set(this.#stateOf(visits.reason));
  }

  /** The rule version this workstation last had, then the server's active one (as the triage screen keeps it). */
  async #loadRules(): Promise<void> {
    try {
      const id = await this.#db.getMeta<string>(RULE_KEY);
      const cached = id ? await this.#db.ruleVersions.get(id) : undefined;
      if (cached && !this.ruleVersion()) this.ruleVersion.set(cached);
    } catch {
      // No local copy: the server's copy below, or no flags (the view says so).
    }
    try {
      const v = await firstValueFrom(
        this.#http.get<Record<string, unknown>>(`${API_BASE}/rules/active`),
      );
      if (v && Array.isArray(v['rules'])) this.ruleVersion.set(v);
    } catch {
      // Offline or refused: keep the local copy.
    }
  }

  #inputsOf(t: Schemas['Triage']): Record<string, unknown> {
    return (t.inputs ?? {}) as Record<string, unknown>;
  }

  #earlier = new Map<string, ReturnType<typeof readingLine>>();
  /** The earlier triages in one line each, flagged readings first; triages never change, so each is worked out once. */
  protected readonly earlier = computed<EarlierTriage[]>(() =>
    this.triages()
      .slice(1)
      .map((t) => ({
        id: t.triageId ?? '',
        time: this.time(t.performedAt),
        zone: t.boardZone ?? t.confirmedZone,
        nurseZone: nurseLoweredRed(t),
        line: this.#earlierLine(t),
        remark: t.remark,
      })),
  );

  #earlierFor: unknown = undefined;
  #earlierLine(t: Schemas['Triage']): ReturnType<typeof readingLine> {
    // A newer rule version (the server's after the local copy) re-flags every line.
    if (this.#earlierFor !== this.ruleVersion()) {
      this.#earlier.clear();
      this.#earlierFor = this.ruleVersion();
    }
    const key = t.triageId ?? '';
    let line = this.#earlier.get(key);
    if (!line) {
      const inputs = this.#inputsOf(t);
      line = readingLine(groupReadings(inputs, flagReadings(this.ruleVersion(), inputs)));
      this.#earlier.set(key, line);
    }
    return line;
  }

  #stateOf(e: unknown): LoadState {
    const status = e instanceof HttpErrorResponse ? e.status : 0;
    return status === 0 ? 'offline' : status === 404 ? 'notfound' : 'error';
  }

  /** Every write: one at a time, signed and queued in the outbox; the sync worker sends it. */
  async #send<P extends CommandPath>(
    kind: string,
    path: P,
    params: Omit<PathParams<P>, 'arrivalId'>,
    body: unknown,
  ): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.error.set(null);
    try {
      const arrivalId = this.arrivalId();
      await this.#commands.send({
        kind,
        path,
        params: { ...params, arrivalId } as PathParams<P>,
        body: body as never,
        arrivalId,
        clinical: true,
      });
      return true;
    } catch (e) {
      this.error.set(e instanceof Error ? e.message : 'Not saved.');
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  protected markSeen(): void {
    void this.#send(
      'RecordSeen',
      '/arrivals/{arrivalId}/seen',
      {},
      {
        performedAt: new Date().toISOString(),
      },
    );
  }

  protected async openSeen(): Promise<void> {
    this.seenOpen.set(true);
    this.seenErrors.set([]);
    if (this.onShift()) return;
    try {
      const res = await firstValueFrom(
        this.#http.get<{ items?: { staffId?: string; displayName?: string }[] }>(
          `${API_BASE}/staff/doctors-on-shift`,
        ),
      );
      this.onShift.set(
        (res.items ?? [])
          .filter((d) => d.staffId && d.displayName)
          .map((d) => ({ staffId: d.staffId!, displayName: d.displayName! })),
      );
    } catch {
      this.onShift.set([]);
    }
  }

  /** ADR 0020 §3: the doctor seen, at a time no later than now and at most 60 minutes back (blank = now). */
  protected async recordSeenFor(): Promise<void> {
    const doctorId = this.seenDoctor();
    const errors: string[] = [];
    if (!doctorId) errors.push('doctor');
    const time = this.seenTime().trim();
    const now = Date.now();
    // A minute or two ahead is this workstation's clock drift: it counts as now.
    const at = Math.min(Date.parse(timeToday(time, now)), now);
    if (time && (!isClock(time) || now - at > 60 * 60_000)) errors.push('time');
    this.seenErrors.set(errors);
    if (errors.length > 0) return;
    const body = { doctorId, performedAt: new Date(at).toISOString() };
    if (await this.#send('RecordSeen', '/arrivals/{arrivalId}/seen', {}, body)) {
      this.seenOpen.set(false);
      this.seenDoctor.set(null);
      this.seenTime.set('');
    }
  }

  // Assessment ---------------------------------------------------------------------------------------------------

  protected startAssessment(): void {
    const latest = this.latestAssessment();
    const t = this.latestTriage();
    if (!latest)
      return this.assessment.set(
        blankAssessment(t && hasInjury(this.#inputsOf(t)) ? 'trauma' : 'medical'),
      );
    const findings: AssessmentDraft['findings'] = {};
    for (const [k, f] of Object.entries(latest.findings ?? {}))
      findings[k as FindingKey] = { text: f?.text ?? '', nad: !!f?.nad };
    this.assessment.set({
      kind: latest.kind,
      findings,
      diagnosis: latest.provisionalDiagnosis ?? '',
      reason: '',
    });
  }

  protected editAssessment(change: Partial<AssessmentDraft>): void {
    this.assessment.update((a) => a && { ...a, ...change });
  }

  protected editFinding(key: FindingKey, change: Partial<{ text: string; nad: boolean }>): void {
    this.assessment.update((a) => {
      if (!a) return a;
      const was = a.findings[key] ?? { text: '', nad: false };
      return { ...a, findings: { ...a.findings, [key]: { ...was, ...change } } };
    });
  }

  protected async saveAssessment(): Promise<void> {
    const draft = this.assessment();
    if (!draft) return;
    const built = assessmentBody(
      draft,
      this.latestAssessment()?.assessmentId ?? null,
      new Date().toISOString(),
    );
    this.assessmentErrors.set(built.errors);
    if (!built.body) return;
    if (await this.#send('RecordAssessment', '/arrivals/{arrivalId}/assessments', {}, built.body))
      this.assessment.set(null);
  }

  // Treatment ----------------------------------------------------------------------------------------------------

  protected editTreatment(change: Partial<TreatmentDraft>): void {
    this.treatment.update((t) => ({ ...t, ...change }));
  }

  protected async saveTreatment(): Promise<void> {
    if (!isClock(this.treatment().time, true)) return this.treatmentErrors.set(['time']);
    const built = treatmentBody(this.treatment(), this.staffId() ?? '', Date.now());
    this.treatmentErrors.set(built.errors);
    if (!built.body) return;
    if (await this.#send('RecordTreatment', '/arrivals/{arrivalId}/treatments', {}, built.body))
      this.treatment.set(blankTreatment());
  }

  protected startAmend(e: Schemas['TreatmentEntry']): void {
    this.amending.set(e.entryId ?? null);
    this.amendErrors.set([]);
    this.amendment.set({
      what: e.what,
      doseRoute: e.doseRoute ?? '',
      time: this.time(e.givenAt),
      reason: '',
    });
  }

  protected editAmendment(change: Partial<TreatmentDraft>): void {
    this.amendment.update((t) => ({ ...t, ...change }));
  }

  protected async saveAmendment(): Promise<void> {
    const entryId = this.amending();
    if (!entryId) return;
    if (!isClock(this.amendment().time, true)) return this.amendErrors.set(['time']);
    const built = amendmentBody(this.amendment(), this.staffId() ?? '', Date.now());
    this.amendErrors.set(built.errors);
    if (!built.body) return;
    const path = '/arrivals/{arrivalId}/treatments/{entryId}/amendments';
    if (await this.#send('AmendTreatment', path, { entryId }, built.body)) this.amending.set(null);
  }

  // MLC and disposition ------------------------------------------------------------------------------------------

  protected async mlc(action: Schemas['RecordMlcEvent']['action']): Promise<void> {
    const built = mlcBody(action, this.mlcNote(), new Date().toISOString());
    this.mlcErrors.set(built.errors);
    if (!built.body) return;
    if (await this.#send('RecordMlcEvent', '/arrivals/{arrivalId}/mlc', {}, built.body))
      this.mlcNote.set('');
  }

  /** The view's disposition component confirms a death itself; this only queues it, once. */
  protected async recordDisposition(kind: DispositionKind): Promise<void> {
    if (this.decided()) return;
    this.#dispositionSending.set(true);
    const body = { kind, note: null, performedAt: new Date().toISOString() };
    // Not queued: the doctor may try again. Queued: closed until the outbox reports the row, which then keeps it closed.
    if (!(await this.#send('RecordDisposition', '/arrivals/{arrivalId}/disposition', {}, body)))
      this.#dispositionSending.set(false);
  }

  /** The Left ED panel confirms it itself; this only queues it, once (ADR 0025). */
  protected async recordLeftEd(): Promise<void> {
    if (this.closed() || !this.decided()) return;
    this.#leftEdSending.set(true);
    const body = { performedAt: new Date().toISOString() };
    if (!(await this.#send('RecordLeftEd', '/arrivals/{arrivalId}/left-ed', {}, body)))
      this.#leftEdSending.set(false);
  }

  /** A call, or "still here" after a hall check (ADR 0026): the server counts it. */
  /** To the Calls panel, with focus on its heading: from the top line, and after an action removes the focused button. */
  protected toCalls(): void {
    const h = document.getElementById('call-t');
    h?.scrollIntoView({ block: 'start' });
    h?.focus({ preventScroll: true });
  }

  protected recordCall(action: 'called' | 'still_here'): void {
    if (this.closed()) return;
    void this.#send(
      'RecordCall',
      '/arrivals/{arrivalId}/calls',
      {},
      {
        action,
        performedAt: new Date().toISOString(),
      },
    );
    // "Still here" removes the focused button: keep the place on the Calls heading.
    if (action === 'still_here') this.toCalls();
  }

  /** The call panel confirms it itself (naming the token); this only queues it, once (ADR 0026). */
  protected async recordLwbs(): Promise<void> {
    if (this.closed()) return;
    this.#lwbsSending.set(true);
    const body = { performedAt: new Date().toISOString() };
    this.toCalls();
    if (!(await this.#send('RecordLwbs', '/arrivals/{arrivalId}/lwbs', {}, body)))
      this.#lwbsSending.set(false);
  }

  // Display helpers ------------------------------------------------------------------------------------------------

  protected time(iso: string | null | undefined): string {
    if (!iso) return '';
    const d = new Date(iso);
    if (Number.isNaN(d.getTime())) return '';
    return d.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' });
  }

  protected date(iso: string | null | undefined): string {
    if (!iso) return '';
    const d = new Date(iso);
    return Number.isNaN(d.getTime())
      ? ''
      : d.toLocaleDateString('en-GB', { day: 'numeric', month: 'short', year: 'numeric' });
  }

  /** "Triaged by Dr Anil K" / "Triaged by Nurse Asha R" (ADR 0022); blank when the API names neither. */
  protected triagedBy(t: Schemas['Triage']): string {
    return triagedByLabel(t.triagedByName, t.triagedByRole);
  }

  protected inputs(t: Schemas['Triage']): TriageFinding[] {
    return triageFindings((t.inputs ?? {}) as Record<string, unknown>);
  }

  protected by(id: string | null | undefined): string {
    if (id && id === this.staffId()) return 'you';
    return this.#doctors.name(id) ?? 'another staff member';
  }

  protected mlcWords(action: string | null | undefined): string {
    return MLC_WORDS[action ?? ''] ?? label(action);
  }

  /** Types "0930" as "09:30" ("9:30" also works): a plain text field with the 24-hour clock, never the browser's time picker. */
  protected clock(e: Event): string {
    const el = e.target as HTMLInputElement;
    const raw = el.value.replace(/[^\d:]/g, '').slice(0, 5);
    const v = !raw.includes(':') && raw.length > 2 ? `${raw.slice(0, 2)}:${raw.slice(2, 4)}` : raw;
    if (v !== el.value) el.value = v;
    return v;
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected pendingLabel(e: OutboxEntry): string {
    const what: Record<string, string> = {
      RecordSeen: 'Seen',
      RecordAssessment: 'Assessment',
      RecordTreatment: 'Treatment entry',
      AmendTreatment: 'Treatment amendment',
      RecordMlcEvent: 'MLC',
      RecordDisposition: 'Disposition',
      RecordLeftEd: 'Left ED',
      RecordCall: 'Call',
      RecordLwbs: 'Left without being seen',
    };
    return what[e.kind] ?? e.kind;
  }
}
