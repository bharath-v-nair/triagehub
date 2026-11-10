import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { TitleCasePipe } from '@angular/common';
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
import { SessionService } from '../../core/session/session.service';
import type { OutboxEntry } from '../../core/store/live-db';
import { LiveDb } from '../../core/store/live-db';
import { CommandService } from '../../core/sync/command.service';
import { timerState } from '../triage/retriage';
import {
  type AssessmentDraft,
  type AssessmentKind,
  DISPOSITIONS,
  type DispositionKind,
  FINDINGS,
  type FindingKey,
  type TreatmentDraft,
  amendmentBody,
  assessmentBody,
  mlcBody,
  treatmentBody,
} from './doctor-command';
import { Icon } from '../../ui/icon';
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { LabelPipe } from '../../core/label.pipe';
import { label } from '../../core/labels';
import { initials, moreUrgentRules } from './board';
import { DoctorNames } from './doctor-names';
import {
  TIMER_TEXT,
  type TriageFinding,
  dispositionLabel,
  timerAttr,
  triageFindings,
} from './labels';
import { WaitCell } from './wait-cell';
import {
  type FlagMap,
  type ReadingGroup,
  flagReadings,
  groupReadings,
} from './patient-view.vitals';
import { PatientReadings } from './patient-view.readings';

type Detail = Schemas['ArrivalDetail'];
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
  imports: [RouterLink, TitleCasePipe, LabelPipe, Icon, ZoneChip, WaitCell, PatientReadings],
  templateUrl: './patient-view.html',
  styleUrl: './patient-view.css',
})
export class PatientView {
  readonly arrivalId = input.required<string>();
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly #commands = inject(CommandService);
  readonly #live = inject(LiveConnection);
  protected readonly staffId = inject(SessionService).staffId;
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
  protected readonly disposition = signal<DispositionKind | null>(null);
  protected readonly confirmDeath = signal(false);
  /** The active rule version: the same limits the triage used flag abnormal readings. */
  protected readonly ruleVersion = signal<unknown>(null);

  protected readonly findings = FINDINGS;
  protected readonly dispositions = DISPOSITIONS;
  protected readonly timerText = TIMER_TEXT;
  protected readonly timerAttr = timerAttr;
  protected readonly dispositionLabel = dispositionLabel;
  protected readonly zoneWord = zoneWord;
  protected readonly initials = initials;

  protected readonly triages = computed(() =>
    [...(this.detail()?.triages ?? [])].sort((a, b) =>
      (b.performedAt ?? '').localeCompare(a.performedAt ?? ''),
    ),
  );
  /** The latest triage's readings as the primary survey, A → E, flagged by the rule version (null: no rule version). */
  protected readonly flags = computed<FlagMap>(() => {
    const t = this.triages()[0];
    return t ? flagReadings(this.ruleVersion(), (t.inputs ?? {}) as Record<string, unknown>) : null;
  });
  protected readonly readings = computed<ReadingGroup[]>(() => {
    const t = this.triages()[0];
    return t ? groupReadings((t.inputs ?? {}) as Record<string, unknown>, this.flags()) : [];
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
      waitingMin: Number.isNaN(at) ? 0 : Math.max(0, Math.floor((this.now() - at) / 60_000)),
      seen: !!d?.firstDoctorAt || !!d?.responsibleDoctorId || d?.status === 'in_treatment',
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
  protected readonly closed = computed(
    () =>
      !!this.detail()?.disposition ||
      this.detail()?.status === 'closed' ||
      !!this.dispositionQueued(),
  );

  constructor() {
    const destroy = inject(DestroyRef);
    const tick = setInterval(() => this.now.set(Date.now()), 15_000);
    let sub: { unsubscribe(): void } | undefined;
    let pendingIds = new Set<string>();
    effect(() => {
      const id = this.arrivalId();
      untracked(() => {
        sub?.unsubscribe();
        void this.load();
        sub = liveQuery(() => this.#db.outbox.where('arrivalId').equals(id).toArray()).subscribe(
          (rows) => {
            this.outbox.set(rows);
            const now = new Set(rows.filter((r) => r.status === 'pending').map((r) => r.id));
            // A command just reached the server: show the server's copy.
            if ([...pendingIds].some((p) => !now.has(p))) void this.load();
            pendingIds = now;
          },
        );
      });
    });
    void this.#loadRules();
    const unlisten = this.#live.listen((name, payload) => {
      const c = payload as Schemas['Change'] | undefined;
      const id = (c?.data as { arrivalId?: string } | null)?.arrivalId ?? c?.entityId;
      if (name === 'change' && id === this.arrivalId()) void this.load();
    });
    destroy.onDestroy(() => {
      clearInterval(tick);
      sub?.unsubscribe();
      unlisten();
    });
  }

  #loads = 0;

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

  // Assessment ---------------------------------------------------------------------------------------------------

  protected startAssessment(): void {
    const latest = this.latestAssessment();
    if (!latest) return this.assessment.set(blankAssessment());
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

  protected chooseDisposition(kind: DispositionKind): void {
    if (this.closed()) return;
    this.disposition.set(kind);
    this.confirmDeath.set(false);
  }

  protected async recordDisposition(): Promise<void> {
    const kind = this.disposition();
    if (!kind || this.closed()) return;
    // A death sets Black and closes the arrival: it takes a second, separate confirmation.
    if (DISPOSITIONS.find((d) => d.kind === kind)?.death && !this.confirmDeath()) {
      this.confirmDeath.set(true);
      return;
    }
    const body = { kind, note: null, performedAt: new Date().toISOString() };
    if (await this.#send('RecordDisposition', '/arrivals/{arrivalId}/disposition', {}, body)) {
      this.confirmDeath.set(false);
    }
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

  /** The rule version this workstation last had, then the server's active one (as the triage screen keeps it). */
  async #loadRules(): Promise<void> {
    try {
      const id = await this.#db.getMeta<string>('activeRuleVersionId');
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

  protected inputs(t: Schemas['Triage']): TriageFinding[] {
    return triageFindings((t.inputs ?? {}) as Record<string, unknown>);
  }

  protected by(id: string | null | undefined): string {
    return id && id === this.staffId() ? 'you' : 'another staff member';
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
    };
    return what[e.kind] ?? e.kind;
  }
}
