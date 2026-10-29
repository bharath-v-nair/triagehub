import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  type ElementRef,
  afterNextRender,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { liveQuery } from 'dexie';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LiveDb } from '../../core/store/live-db';
import { CommandService } from '../../core/sync/command.service';
import {
  type ArrivalMode,
  type FieldName,
  type PatientSummary,
  type RegistrationForm,
  type RegistrationKind,
  type Sex,
  type SkipReason,
  blankForm,
  buildRegistration,
} from './registration-command';

type SearchState = 'idle' | 'searching' | 'done' | 'offline' | 'error' | 'signin';
interface Issued {
  arrivalId: string;
  commandId: string;
  label: string;
  token: string | null;
}

const SEXES: { value: Sex; label: string }[] = [
  { value: 'male', label: 'Male' },
  { value: 'female', label: 'Female' },
  { value: 'other', label: 'Other' },
];
const MODES: { value: ArrivalMode; label: string }[] = [
  { value: 'walk_in', label: 'Walk-in' },
  { value: 'ambulance', label: 'Ambulance' },
  { value: 'referral', label: 'Referred' },
  { value: 'police', label: 'Police' },
  { value: 'other', label: 'Other' },
];
const SKIPS: { value: SkipReason; label: string }[] = [
  { value: 'no_phone', label: 'Has none' },
  { value: 'unconscious', label: 'Unconscious' },
  { value: 'refused', label: 'Refused' },
  { value: 'not_known', label: 'Not known' },
];

/**
 * S2 registration desk (ADR 0017, LLD §4.1): keyboard-first search, then new / unknown / found patient. The arrival is
 * saved through the outbox with a client UUIDv7, so a lost connection never loses it; the token shows once the server
 * has issued it.
 */
@Component({
  selector: 'th-registration-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  templateUrl: './registration-screen.html',
  styleUrl: './registration-screen.css',
  host: { '(keydown)': 'onKey($event)' },
})
export class RegistrationScreen {
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly #commands = inject(CommandService);
  readonly #destroy = inject(DestroyRef);
  protected readonly searchBox = viewChild<ElementRef<HTMLInputElement>>('searchBox');

  protected readonly sexes = SEXES;
  protected readonly modes = MODES;
  protected readonly skips = SKIPS;
  protected readonly query = signal('');
  protected readonly searchState = signal<SearchState>('idle');
  protected readonly results = signal<PatientSummary[]>([]);
  /** The query that found `results`, for the exact lookup of a masked match (ADR 0015 B9). */
  #resultsQuery = '';
  protected readonly busy = signal(false);
  protected readonly directoryAvailable = signal(true);
  protected readonly form = signal<RegistrationForm | null>(null);
  protected readonly errors = signal<FieldName[]>([]);
  protected readonly issued = signal<Issued | null>(null);
  protected readonly saveError = signal<string | null>(null);
  #searchTimer: ReturnType<typeof setTimeout> | undefined;
  #searchSeq = 0;
  #watch: { unsubscribe(): void } | undefined;

  constructor() {
    afterNextRender(() => this.searchBox()?.nativeElement.focus());
    this.#destroy.onDestroy(() => {
      clearTimeout(this.#searchTimer);
      this.#watch?.unsubscribe();
    });
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected hasError(f: FieldName): boolean {
    return this.errors().includes(f);
  }

  protected onQuery(q: string): void {
    this.query.set(q);
    clearTimeout(this.#searchTimer);
    // Results from an older query are never offered for the new one.
    this.#searchSeq++;
    this.results.set([]);
    this.searchState.set('idle');
    if (q.trim().length < 3) return;
    this.#searchTimer = setTimeout(() => void this.#search(q.trim()), 250);
  }

  async #search(q: string): Promise<void> {
    const seq = ++this.#searchSeq;
    this.searchState.set('searching');
    try {
      const res = await firstValueFrom(
        this.#http.get<{ items?: PatientSummary[]; directoryAvailable?: boolean }>(
          `${API_BASE}/patients/search`,
          { params: { q }, headers: { 'X-User-Activity': '1' } },
        ),
      );
      if (seq !== this.#searchSeq) return;
      this.results.set(res.items ?? []);
      this.#resultsQuery = q;
      this.directoryAvailable.set(res.directoryAvailable !== false);
      this.searchState.set('done');
    } catch (e) {
      if (seq !== this.#searchSeq) return;
      // A failed search is never shown as "no match": that would invite a duplicate patient.
      const status = e instanceof HttpErrorResponse ? e.status : 0;
      this.searchState.set(status === 0 ? 'offline' : status === 401 ? 'signin' : 'error');
    }
  }

  protected start(kind: RegistrationKind, found: PatientSummary | null = null): void {
    const f = blankForm(kind, found ? this.#resultsQuery : this.query());
    // A typed name that found nobody is the new patient's name.
    if (kind === 'new' && !/^[0-9+ -]+$/.test(this.query().trim())) f.name = this.query().trim();
    f.found = found;
    this.form.set(f);
    this.errors.set([]);
    this.issued.set(null);
    this.saveError.set(null);
  }

  protected set<K extends keyof RegistrationForm>(key: K, value: RegistrationForm[K]): void {
    const f = this.form();
    if (f) this.form.set({ ...f, [key]: value });
  }

  protected skipValue(e: Event): SkipReason | null {
    const v = (e.target as HTMLSelectElement).value;
    return v === '' ? null : (v as SkipReason);
  }

  protected async register(e: Event): Promise<void> {
    e.preventDefault();
    const f = this.form();
    if (!f || this.busy()) return;
    const arrivedAt = new Date().toISOString();
    const ids = { arrivalId: uuidv7(), patientId: uuidv7(), arrivedAt };
    const { errors, body } = buildRegistration(f, ids);
    this.errors.set(errors);
    if (!body) return;
    this.busy.set(true);
    const label = body.isUnknown
      ? (body.unknownLabel ?? 'Unknown patient')
      : (body.newPatient?.name ?? f.found?.name ?? '');
    try {
      const entry = await this.#commands.send({
        kind: 'RegisterArrival',
        path: '/arrivals',
        params: {},
        body,
        arrivalId: ids.arrivalId,
        clinical: true,
        apply: async (db) => {
          await db.arrivals.put({
            arrivalId: ids.arrivalId,
            patientLabel: label,
            token: null,
            arrivedAt,
            status: body.broughtDeadAwaitingDoctor ? 'awaiting_death_confirmation' : 'waiting',
          });
        },
      });
      this.form.set(null);
      this.issued.set({ arrivalId: ids.arrivalId, commandId: entry.id, label, token: null });
      this.#watchToken(entry.id);
    } catch (err) {
      this.saveError.set(err instanceof Error ? err.message : 'Not saved.');
    } finally {
      this.busy.set(false);
    }
  }

  #watchToken(commandId: string): void {
    this.#watch?.unsubscribe();
    this.#watch = liveQuery(() => this.#db.outbox.where('id').equals(commandId).first()).subscribe(
      (entry) => {
        const token = (entry?.result as Schemas['Arrival'] | undefined)?.token;
        const current = this.issued();
        if (token && current?.commandId === commandId) {
          this.issued.set({ ...current, token });
          void this.#db.arrivals.update(current.arrivalId, { token });
        }
      },
    );
  }

  protected printSlip(arrivalId: string): void {
    globalThis.open?.(`${API_BASE}/arrivals/${encodeURIComponent(arrivalId)}/slip`, '_blank');
  }

  protected next(): void {
    this.#watch?.unsubscribe();
    this.issued.set(null);
    this.form.set(null);
    this.query.set('');
    this.results.set([]);
    this.searchState.set('idle');
    this.searchBox()?.nativeElement.focus();
  }

  /** Shortcuts never throw away a form being filled in; Cancel does that. */
  protected onKey(e: KeyboardEvent): void {
    if (this.form()) return;
    if (e.key === 'F2') {
      e.preventDefault();
      this.start('new');
    } else if (e.key === 'F3') {
      e.preventDefault();
      this.start('unknown');
    } else if (e.key === 'Escape') {
      this.next();
    }
  }
}
