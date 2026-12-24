import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  type ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { DomSanitizer, type SafeResourceUrl } from '@angular/platform-browser';
import { liveQuery } from 'dexie';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LiveDb } from '../../core/store/live-db';
import { CommandService } from '../../core/sync/command.service';
import { type TodayRow, registeredToday } from './registered-today';
import {
  type ArrivalMode,
  type FieldName,
  type FormSex,
  type PatientSummary,
  type RegistrationForm,
  type RegistrationKind,
  type SkipReason,
  blankForm,
  buildRegistration,
  noSignsOfLifeForm,
} from './registration-command';

type SearchState = 'idle' | 'searching' | 'done' | 'offline' | 'error' | 'signin';
interface Issued {
  arrivalId: string;
  commandId: string;
  label: string;
  summary: string;
  time: string;
  token: string | null;
  noSignsOfLife: boolean;
}
interface NoSignsDraft {
  name: string;
  age: string;
  sex: FormSex | null;
  mode: ArrivalMode;
}

const blankNoSigns = (): NoSignsDraft => ({
  name: '',
  age: '',
  sex: 'not_sure',
  mode: 'walk_in',
});

const SEXES: { value: FormSex; label: string }[] = [
  { value: 'male', label: 'Male' },
  { value: 'female', label: 'Female' },
  { value: 'other', label: 'Other' },
];
/** An unknown patient's sex may be unclear on arrival (audit 4 Nov): "Not sure" replaces "Other". */
const UNKNOWN_SEXES: { value: FormSex; label: string }[] = [
  { value: 'male', label: 'Male' },
  { value: 'female', label: 'Female' },
  { value: 'not_sure', label: 'Not sure' },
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
const SEX_SHORT: Record<string, string> = { male: 'M', female: 'F', other: 'O', not_sure: '?' };
const IST_TIME = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

function editable(t: EventTarget | null): boolean {
  return (
    t instanceof HTMLElement &&
    (t.isContentEditable || ['INPUT', 'TEXTAREA', 'SELECT'].includes(t.tagName))
  );
}

/**
 * S2 registration desk (ADR 0017, LLD §4.1; direction D, ADR 0019): keyboard-first search, then new / unknown / found
 * patient, or F4 for an arrival with no signs of life. The arrival is saved through the outbox with a client UUIDv7, so
 * a lost connection never loses it; the token and the slip show once the server has issued it. "Registered today" is
 * this desk's own store, not a server list.
 */
@Component({
  selector: 'th-registration-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [NgTemplateOutlet],
  templateUrl: './registration-screen.html',
  styleUrl: './registration-screen.css',
  // On the document, so the desk keys work wherever focus is (also after a click on an empty part of the page).
  host: { '(document:keydown)': 'onKey($event)' },
})
export class RegistrationScreen {
  readonly #http = inject(HttpClient);
  readonly #db = inject(LiveDb);
  readonly #commands = inject(CommandService);
  readonly #injector = inject(Injector);
  readonly #sanitizer = inject(DomSanitizer);
  protected readonly searchBox = viewChild<ElementRef<HTMLInputElement>>('searchBox');
  protected readonly formEl = viewChild<ElementRef<HTMLFormElement>>('formEl');
  protected readonly noSignsDialog = viewChild<ElementRef<HTMLDialogElement>>('noSignsDialog');

  protected readonly modes = MODES;
  protected readonly skips = SKIPS;
  protected readonly unknownSexes = UNKNOWN_SEXES;
  protected readonly query = signal('');
  protected readonly searchState = signal<SearchState>('idle');
  protected readonly results = signal<PatientSummary[]>([]);
  /** The highlighted search match (arrows move it, Enter opens it). */
  protected readonly active = signal(0);
  /** The query that found `results`, for the exact lookup of a masked match (ADR 0015 B9). */
  #resultsQuery = '';
  protected readonly busy = signal(false);
  protected readonly directoryAvailable = signal(true);
  protected readonly form = signal<RegistrationForm | null>(null);
  /** Something was typed or picked: Esc then asks twice before it throws the form away. */
  protected readonly dirty = signal(false);
  protected readonly escArmed = signal(false);
  protected readonly errors = signal<FieldName[]>([]);
  protected readonly issued = signal<Issued | null>(null);
  protected readonly saveError = signal<string | null>(null);
  protected readonly noSigns = signal<NoSignsDraft>(blankNoSigns());
  protected readonly noSignsErrors = signal<FieldName[]>([]);
  protected readonly today = signal<TodayRow[]>([]);
  /** The slip being sent to the printer (a hidden frame loads it, then prints). */
  protected readonly printing = signal<{ id: string; url: SafeResourceUrl } | null>(null);
  protected readonly sexes = computed(() =>
    this.form()?.kind === 'unknown' ? UNKNOWN_SEXES : SEXES,
  );
  protected readonly previewUrl = computed(() => {
    const i = this.issued();
    return i?.token ? this.#slipUrl(i.arrivalId) : null;
  });
  #searchTimer: ReturnType<typeof setTimeout> | undefined;
  #searchSeq = 0;
  #watch: { unsubscribe(): void } | undefined;

  constructor() {
    afterNextRender(() => this.searchBox()?.nativeElement.focus());
    const todayWatch = liveQuery(() => this.#db.arrivals.toArray()).subscribe((rows) =>
      this.today.set(registeredToday(rows, new Date())),
    );
    inject(DestroyRef).onDestroy(() => {
      clearTimeout(this.#searchTimer);
      this.#watch?.unsubscribe();
      todayWatch.unsubscribe();
    });
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected hasError(f: FieldName): boolean {
    return this.errors().includes(f);
  }

  /** "Unknown male ~40", or "Unknown ~40" when the sex is not sure: what the board and the display call them. */
  protected unknownLabel(sex: FormSex | null, age: string): string {
    const a = age.trim() === '' ? '' : ` ~${age.trim()}`;
    return sex && sex !== 'not_sure' ? `Unknown ${sex}${a}` : `Unknown${a}`;
  }

  /** The unknown patient's heading: what the board will call them, or "Unknown patient" before sex or age. */
  protected unknownTitle(sex: FormSex | null, age: string): string {
    const label = this.unknownLabel(sex, age);
    return label === 'Unknown' ? 'Unknown patient' : label;
  }

  /** "female · 52 y" for a found patient's heading; only the parts the record has. */
  protected foundMeta(p: PatientSummary): string {
    const age = p.ageYears ?? p.ageBand ?? null;
    return [p.sex, age === null ? null : `${age} y`].filter(Boolean).join(' · ');
  }

  /** Arrows move the choice inside a blank-reason group (one Tab stop per group, as a radio group should). */
  protected skipKey(e: KeyboardEvent, field: 'phoneSkipReason' | 'addressSkipReason'): void {
    const step = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
    if (!step) return;
    e.preventDefault();
    // Read the choice from the form, not the template: a second arrow can come before the next render.
    const at = SKIPS.findIndex((s) => s.value === this.form()?.[field]);
    const next =
      at < 0 ? (step > 0 ? 0 : SKIPS.length - 1) : (at + step + SKIPS.length) % SKIPS.length;
    this.set(field, SKIPS[next].value);
    // Focus moves with the choice now, so the next key acts on the chip the eye is on.
    const chips = (e.currentTarget as HTMLElement).parentElement?.children;
    (chips?.item(next) as HTMLElement | null)?.focus();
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
        this.#http.post<{ items?: PatientSummary[]; directoryAvailable?: boolean }>(
          `${API_BASE}/patients/search`,
          { q }, // in the body: an address can end up in a log
          { headers: { 'X-User-Activity': '1' } },
        ),
      );
      if (seq !== this.#searchSeq) return;
      this.results.set(res.items ?? []);
      this.active.set(0);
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
    this.dirty.set(false);
    this.escArmed.set(false);
    this.errors.set([]);
    this.issued.set(null);
    this.saveError.set(null);
    afterNextRender(
      () =>
        this.formEl()
          ?.nativeElement.querySelector<HTMLElement>('input, select, button[role="radio"]')
          ?.focus(),
      { injector: this.#injector },
    );
  }

  protected set<K extends keyof RegistrationForm>(key: K, value: RegistrationForm[K]): void {
    const f = this.form();
    if (!f) return;
    this.form.set({ ...f, [key]: value });
    this.dirty.set(true);
    this.escArmed.set(false);
  }

  protected async register(e: Event): Promise<void> {
    e.preventDefault();
    const f = this.form();
    if (!f || this.busy()) return;
    if (await this.#send(f, (errs) => this.errors.set(errs))) this.form.set(null);
  }

  /** Builds and queues the arrival; false (nothing sent) when the form has errors or the save failed. */
  async #send(f: RegistrationForm, onErrors: (e: FieldName[]) => void): Promise<boolean> {
    const arrivedAt = new Date().toISOString();
    const ids = { arrivalId: uuidv7(), patientId: uuidv7(), arrivedAt };
    const { errors, body } = buildRegistration(f, ids);
    onErrors(errors);
    if (!body) return false;
    this.busy.set(true);
    this.saveError.set(null);
    const label = body.isUnknown
      ? (body.unknownLabel ?? 'Unknown patient')
      : (body.newPatient?.name ?? f.found?.name ?? '');
    const sex = body.newPatient ? (f.sex ?? body.newPatient.sex) : f.found?.sex;
    const age = body.newPatient?.ageEstimateYears ?? f.found?.ageYears ?? f.found?.ageBand ?? '?';
    // An unknown patient's label already says sex and age ("Unknown male ~40").
    const summary = body.isUnknown ? '' : `${SEX_SHORT[sex ?? ''] ?? '?'} · ${age}`;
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
            summary,
            token: null,
            arrivedAt,
            status: body.broughtDeadAwaitingDoctor ? 'awaiting_death_confirmation' : 'waiting',
          });
        },
      });
      this.issued.set({
        arrivalId: ids.arrivalId,
        commandId: entry.id,
        label,
        summary,
        time: IST_TIME.format(new Date(arrivedAt)),
        token: null,
        noSignsOfLife: body.broughtDeadAwaitingDoctor === true,
      });
      this.#watchToken(entry.id);
      return true;
    } catch (err) {
      this.saveError.set(err instanceof Error ? err.message : 'Not saved.');
      return false;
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
        if (token && current?.commandId === commandId && !current.token) {
          this.issued.set({ ...current, token });
          void this.#db.arrivals.update(current.arrivalId, { token });
          // Enter registers and prints (mockup S2): the slip goes to the printer once its token exists.
          this.print(current.arrivalId);
        }
      },
    );
  }

  #slipUrl(arrivalId: string): SafeResourceUrl {
    // Our own API path with a client-made UUID, encoded: safe to frame.
    return this.#sanitizer.bypassSecurityTrustResourceUrl(
      `${API_BASE}/arrivals/${encodeURIComponent(arrivalId)}/slip`,
    );
  }

  protected print(arrivalId: string): void {
    this.printing.set({ id: arrivalId, url: this.#slipUrl(arrivalId) });
  }

  protected printLoaded(e: Event): void {
    if (!this.printing()) return;
    (e.target as HTMLIFrameElement).contentWindow?.print();
    this.printing.set(null);
  }

  /** Closes the form and keeps the search, so the desk can pick another match. */
  protected closeForm(): void {
    this.form.set(null);
    this.dirty.set(false);
    this.escArmed.set(false);
    this.errors.set([]);
    this.saveError.set(null);
    this.searchBox()?.nativeElement.focus();
  }

  protected next(): void {
    this.#watch?.unsubscribe();
    this.issued.set(null);
    this.form.set(null);
    this.dirty.set(false);
    this.escArmed.set(false);
    this.query.set('');
    this.results.set([]);
    this.searchState.set('idle');
    this.searchBox()?.nativeElement.focus();
  }

  /** Runs the same search again (after "eHealth did not answer"), without retyping. */
  protected retrySearch(): void {
    const q = this.query().trim();
    if (q.length >= 3) void this.#search(q);
  }

  /** Asked before another screen replaces this one: the half-filled form lives only here. */
  mayLeave(): boolean {
    return (
      !this.form() ||
      !this.dirty() ||
      confirm('This registration is not saved. Leave it and lose what you typed?')
    );
  }

  #noSignsOpen(): boolean {
    return this.noSignsDialog()?.nativeElement.open === true;
  }

  /** Opens in the same keystroke (no render wait), so an age typed straight after F4 lands in the age field. */
  protected openNoSigns(): void {
    const dialog = this.noSignsDialog()?.nativeElement;
    if (!dialog || dialog.open) return;
    // Sex starts at "Not sure" (sent as other, so the pregnancy question is still asked): only the age stops F4.
    this.noSigns.set(blankNoSigns());
    this.noSignsErrors.set([]);
    dialog.querySelector('form')?.reset();
    dialog.showModal();
    dialog.querySelector<HTMLInputElement>('#nsl-age')?.focus();
  }

  protected setNoSigns<K extends keyof NoSignsDraft>(key: K, value: NoSignsDraft[K]): void {
    this.noSigns.set({ ...this.noSigns(), [key]: value });
  }

  protected closeNoSigns(): void {
    this.noSignsDialog()?.nativeElement.close();
  }

  protected async registerNoSigns(e: Event): Promise<void> {
    e.preventDefault();
    const d = this.noSigns();
    if (!this.#noSignsOpen() || this.busy()) return;
    if (await this.#send(noSignsOfLifeForm(d), (errs) => this.noSignsErrors.set(errs))) {
      this.closeNoSigns();
      this.form.set(null);
    }
  }

  /** Desk keys (legend under the search): `/` search, arrows + Enter pick a match, F2 / F3 / F4, Esc. */
  protected onKey(e: KeyboardEvent): void {
    // The dialog handles its own keys; Esc there fires its cancel event.
    if (this.#noSignsOpen()) return;
    // An armed Esc lasts for one key: anything else keeps the form.
    if (e.key !== 'Escape') this.escArmed.set(false);
    const inSearch = e.target === this.searchBox()?.nativeElement;
    const n = this.results().length;
    if (e.key === '/' && !editable(e.target)) {
      e.preventDefault();
      this.searchBox()?.nativeElement.focus();
    } else if (inSearch && n > 0 && (e.key === 'ArrowDown' || e.key === 'ArrowUp')) {
      e.preventDefault();
      this.active.set((this.active() + (e.key === 'ArrowDown' ? 1 : n - 1)) % n);
    } else if (inSearch && n > 0 && e.key === 'Enter') {
      e.preventDefault();
      this.start('found', this.results()[this.active()]);
    } else if (e.key === 'F4') {
      // Never blocked by a form in progress: the form stays under the dialog.
      e.preventDefault();
      this.openNoSigns();
    } else if (e.key === 'F2' || e.key === 'F3') {
      e.preventDefault();
      // Shortcuts never throw away a form being filled in.
      if (!this.dirty()) this.start(e.key === 'F2' ? 'new' : 'unknown');
    } else if (e.key === 'Escape') {
      if (!this.form()) this.next();
      else if (!this.dirty() || this.escArmed()) this.closeForm();
      else this.escArmed.set(true);
    }
  }
}
