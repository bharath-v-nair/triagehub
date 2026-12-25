import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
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
} from '@angular/core';
import { type Subscription, timeout } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { uuidv7 } from '../../core/ids/uuidv7';
import { LockService } from '../../core/lock/lock.service';
import { SessionService } from '../../core/session/session.service';
import { type Listening, Speech, type SpeechLang } from '../../core/speech/speech';
import { LiveDb } from '../../core/store/live-db';
import { Icon } from '../../ui/icon';
import type { TriageForm } from './triage-command';
import {
  MICROPHONE,
  NO_AI,
  type VoiceReply,
  type VoiceRow,
  type VoiceValue,
  emptyText,
  fieldsOf,
  inForm,
  leftEmpty,
  rows,
} from './voice-view';

const MAX_CHARS = 600;
const TIME_LIMIT = 20_000;
/** The reply of the rules alone has no call to review. */
const NO_CALL = '00000000-0000-0000-0000-000000000000';
/** A second tap this soon after a decision is a slip: the next value may have moved under the finger. */
const DOUBLE_TAP = 400;
const OFF = 'Voice entry is switched off here. Type the readings in the form.';

function failure(err: unknown): string {
  const status = err instanceof HttpErrorResponse ? err.status : -1;
  if (status === 0) return 'No connection. Type the readings in the form, or try again.';
  if (status === 401) return 'Sign in again to use voice entry. The form still works.';
  if (status === 403) return 'Your role cannot use voice entry. Type the readings in the form.';
  return 'Voice entry did not answer. Type the readings in the form, or try again.';
}

/**
 * "Say or paste the readings" (AI1, ADR 0048): one sentence to values that the server has checked against the words. No
 * value reaches the form before the nurse taps it, and the form never needs this panel. It sits in the form, not in a
 * dialog, so typing goes on beside it.
 */
@Component({
  selector: 'th-voice-entry',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  host: { '(keydown.enter)': 'once($event)' },
  templateUrl: './voice-entry.html',
  styleUrl: './voice-entry.css',
})
export class VoiceEntry {
  readonly #http = inject(HttpClient);
  readonly #speech = inject(Speech);
  readonly #db = inject(LiveDb);
  readonly #session = inject(SessionService);
  readonly #lock = inject(LockService);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef);
  readonly #injector = inject(Injector);

  /** A change of patient drops the words, the values and a late answer. */
  readonly patientKey = input.required<unknown>();
  readonly form = input.required<TriageForm>();
  readonly use = output<VoiceValue>();
  /** Undo of a used value: the fields as they were before it. */
  readonly restore = output<Partial<TriageForm>>();

  protected readonly max = MAX_CHARS;
  protected readonly noAi = NO_AI;
  protected readonly open = signal(false);
  protected readonly blocked = signal<string | null>(null);
  protected readonly microphone = signal(false);
  protected readonly examples = signal<string[]>([]);
  protected readonly lang = signal<SpeechLang>('en-IN');
  protected readonly text = signal('');
  protected readonly listening = signal(false);
  protected readonly busy = signal(false);
  protected readonly message = signal<string | null>(null);
  protected readonly reply = signal<VoiceReply | null>(null);
  protected readonly decided = signal<ReadonlyMap<string, 'used' | 'refused'>>(new Map());
  /** Set when the nurse went on to the save step with something still open here. */
  protected readonly reminded = signal(false);

  protected readonly length = computed(() => this.text().trim().length);
  protected readonly tooLong = computed(() => this.length() > MAX_CHARS);
  protected readonly canRead = computed(
    () => !this.busy() && !this.listening() && this.length() > 0 && !this.tooLong(),
  );
  protected readonly rows = computed(() => rows(this.reply(), this.form()));
  protected readonly leftEmpty = computed(() => leftEmpty(this.reply()));
  protected readonly emptyText = computed(() => {
    const r = this.reply();
    return r && r.values.length === 0 ? emptyText(r) : '';
  });
  protected readonly undecided = computed(
    () => this.rows().filter((r) => !r.same && !this.decided().has(r.sign)).length,
  );
  /** Something heard here is neither in the form nor refused yet: a save now would lose it without a word. */
  readonly holds = computed(
    () => this.listening() || this.busy() || this.undecided() > 0 || this.unread(),
  );
  /** Words that nobody has read yet: they may name a reading that is not in the form. */
  protected readonly unread = computed(() => this.length() > 0 && !this.reply());
  readonly #edited = new Set<string>();

  /** With values on screen the words shrink to one line, so the values are in sight. */
  protected readonly compact = computed(() => this.rows().length > 0);
  readonly #before = new Map<string, Partial<TriageForm>>();
  #tappedAt = 0;
  #listening: Listening | null = null;
  #request: Subscription | null = null;
  #features: Subscription | null = null;

  constructor() {
    effect(() => {
      this.patientKey();
      untracked(() => this.#reset());
    });
    // A used value that the nurse changed later counts as edited, not as right. Noted here, before a new patient blanks the form.
    effect(() => {
      for (const r of this.rows()) {
        if (this.state(r) === 'changed') this.#edited.add(r.sign);
        else this.#edited.delete(r.sign);
      }
    });
    // A locked tablet does not listen. The words so far are thrown away.
    effect(() => {
      if (this.#lock.locked()) untracked(() => this.#silence());
    });
    const hidden = () => document.hidden && this.#silence();
    document.addEventListener('visibilitychange', hidden);
    inject(DestroyRef).onDestroy(() => {
      document.removeEventListener('visibilitychange', hidden);
      this.#reset();
    });
  }

  protected show(): void {
    this.open.set(true);
    this.#focus('#ve-title');
    this.load();
    void this.#db
      .getMeta<SpeechLang>(this.#langKey())
      .then((l) => l && this.lang.set(l))
      .catch(() => undefined);
  }

  protected load(): void {
    this.blocked.set(null);
    this.#features?.unsubscribe();
    this.#features = this.#http
      .get<{
        features: { feature: string; enabled: boolean }[];
        voice?: { microphone: boolean; examples: string[] };
      }>(`${API_BASE}/ai/features`)
      .pipe(timeout(TIME_LIMIT))
      .subscribe({
        next: (r) => {
          const on = r.features.some((f) => f.feature === 'voice-vitals' && f.enabled);
          this.blocked.set(on ? null : OFF);
          this.microphone.set(on && !!r.voice?.microphone);
          this.examples.set(r.voice?.examples ?? []);
        },
        error: (err) => this.blocked.set(failure(err)),
      });
  }

  /** Closing keeps nothing: an open value is asked about first. */
  protected close(): void {
    if (this.holds()) {
      this.remind();
      return;
    }
    this.#reset();
    this.#focus('#ve-open');
  }

  /** From the form's save step: lead the nurse to what is still open. */
  remind(): void {
    this.reminded.set(true);
    this.#focus('#ve-remind');
  }

  protected pickLang(lang: SpeechLang): void {
    this.lang.set(lang);
    void this.#db.setMeta(this.#langKey(), lang).catch(() => undefined);
  }

  protected speechWorks(): boolean {
    return this.#speech.supported();
  }

  protected talk(): void {
    if (this.listening()) {
      this.#listening?.stop();
      return;
    }
    if (this.undecided() > 0) {
      this.remind();
      return;
    }
    this.#clear();
    this.listening.set(true);
    this.#listening = this.#speech.listen(this.lang(), {
      heard: (text) => this.text.set(text),
      ended: (text, problem) => {
        this.#listening = null;
        this.listening.set(false);
        this.text.set(text);
        if (problem) this.message.set(MICROPHONE[problem]);
        else if (!text)
          this.message.set('Nothing was heard. Tap the microphone and say it again, or type.');
        else this.read();
      },
    });
  }

  protected edit(e: Event): void {
    this.#drop();
    this.text.set((e.target as HTMLTextAreaElement).value);
  }

  protected example(text: string): void {
    if (this.holds()) {
      this.remind();
      return;
    }
    this.#clear();
    this.text.set(text);
    this.read();
  }

  protected read(): void {
    if (!this.canRead()) return;
    this.#drop();
    this.busy.set(true);
    this.#request = this.#http
      .post<VoiceReply>(`${API_BASE}/ai/voice/read`, { transcript: this.text().trim() })
      .pipe(timeout(TIME_LIMIT))
      .subscribe({
        next: (r) => {
          this.busy.set(false);
          this.reply.set(r);
          this.#tappedAt = performance.now();
          if (r.values.length > 0) this.#focus('#ve-done');
        },
        error: (err) => {
          this.busy.set(false);
          this.message.set(failure(err));
        },
      });
  }

  protected cancel(): void {
    this.#silence();
    this.#drop();
  }

  /** The way on when the words cannot be read: the nurse says that they are not needed. */
  protected dropWords(): void {
    this.#clear();
    this.#focus('#ve-title');
  }

  /** A held Enter key answers one value, not the next ones too. */
  protected once(e: Event): void {
    if ((e as KeyboardEvent).repeat && e.target instanceof HTMLButtonElement) e.preventDefault();
  }

  /** Back to the text box. An open value is asked about first. */
  protected changeWords(): void {
    if (this.holds()) {
      this.remind();
      return;
    }
    this.#drop();
    this.#focus('#ve-text');
  }

  protected take(row: VoiceRow): void {
    if (this.#slip()) return;
    this.#before.set(row.sign, fieldsOf(this.form(), row.sign));
    this.use.emit(row);
    this.#decide(row, 'used');
  }

  protected refuse(row: VoiceRow): void {
    if (!this.#slip()) this.#decide(row, 'refused');
  }

  protected undo(row: VoiceRow): void {
    if (this.#slip()) return;
    this.#tappedAt = performance.now();
    const before = this.#before.get(row.sign);
    if (before) this.restore.emit(before);
    this.#before.delete(row.sign);
    this.decided.update((d) => new Map([...d].filter(([sign]) => sign !== row.sign)));
    this.#focus(`.ve-row[data-sign="${row.sign}"] .btn`);
  }

  protected state(row: VoiceRow): 'open' | 'used' | 'changed' | 'refused' | 'same' {
    const decision = this.decided().get(row.sign);
    if (decision === 'used' && !row.same) return 'changed';
    return decision ?? (row.same ? 'same' : 'open');
  }

  /** Buttons on a row of their own. It stays so after the decision: a row that shrinks moves the next value. */
  protected tall(row: VoiceRow): boolean {
    const before = this.#before.get(row.sign);
    const current = before ? inForm({ ...this.form(), ...before }, row.sign) : row.current;
    return !!row.note || (this.state(row) !== 'same' && !!current);
  }

  #slip(): boolean {
    return performance.now() - this.#tappedAt < DOUBLE_TAP;
  }

  #decide(row: VoiceRow, decision: 'used' | 'refused'): void {
    this.#tappedAt = performance.now();
    this.decided.update((d) => new Map(d).set(row.sign, decision));
    if (this.undecided() === 0) this.reminded.set(false);
    // The button that was tapped is gone: go to the next open value, or to the line that says all is done.
    this.#focus('.ve-row[data-state="open"] .btn', '#ve-done');
  }

  /** What the nurse did, once, when the values leave the screen: an undo before that leaves no wrong row. */
  #review(): void {
    const callId = this.reply()?.callId;
    const fields = [...this.decided()].map(([field, d]) => ({
      field,
      decision: d === 'refused' ? 'rejected' : this.#edited.has(field) ? 'edited' : 'accepted',
    }));
    if (!callId || callId === NO_CALL || fields.length === 0) return;
    // The ledger only counts how good the proposals are: a lost row never disturbs the triage.
    this.#http
      .post(
        `${API_BASE}/ai/calls/${callId}/reviews`,
        { fields },
        { headers: { 'Idempotency-Key': uuidv7() } },
      )
      .subscribe({ error: () => undefined });
  }

  #langKey(): string {
    return `voiceLang:${this.#session.staffId() ?? ''}`;
  }

  #focus(...selectors: string[]): void {
    afterNextRender(
      () => {
        const el = selectors
          .map((s) => this.#host.nativeElement.querySelector<HTMLElement>(s))
          .find((x) => x);
        // The whole row, so that its warning is in sight with its buttons.
        (el?.closest('.ve-row') ?? el)?.scrollIntoView({ block: 'nearest' });
        el?.focus({ preventScroll: true });
      },
      { injector: this.#injector },
    );
  }

  #silence(): void {
    if (!this.#listening) return;
    this.#listening.cancel();
    this.#listening = null;
    this.listening.set(false);
    this.text.set('');
  }

  /** The answer belongs to the words it came from: when they change, it goes. */
  #drop(): void {
    this.#review();
    this.#before.clear();
    this.#edited.clear();
    this.#request?.unsubscribe();
    this.#request = null;
    this.busy.set(false);
    this.reply.set(null);
    this.decided.set(new Map());
    this.message.set(null);
    this.reminded.set(false);
  }

  #clear(): void {
    this.#drop();
    this.text.set('');
  }

  #reset(): void {
    this.#silence();
    this.#features?.unsubscribe();
    this.#clear();
    this.open.set(false);
  }
}
