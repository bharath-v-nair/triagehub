import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
} from '@angular/core';
import { takeUntilDestroyed } from '@angular/core/rxjs-interop';
import { type Observable, firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { UNREACHABLE, failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { cellText, columnTitle, numericColumns, reportRows, resultNotes } from './data-view';

type Draft = Schemas['DataDraft'];
type Run = Schemas['DataRun'];
type Report = Schemas['DataReport'];

const MAX_CHARS = 300;
const WEEKS = Array.from({ length: 13 }, (_, i) => i + 1);

/** Questions the hosted demo has recorded answers for (docs/evals/data-assistant.md); the last one is refused. */
const EXAMPLES = [
  'How many Red patients came by ambulance at night in week 12?',
  'Give the median triage time for each week from 5 to 13, one row per week.',
  'What share of the patients who came at night in week 12 were triaged in the app?',
  'Should the patient with chest pain in bed 4 be Red?',
];

const NOT_RUN = 'Not run yet.';
const SIGNED_OUT = 'Sign in again to use the pilot data.';

/** After an approval, never "not run": a run with no answer may still have reached the database. */
function runWord(reply: Run | null): string {
  if (reply?.outcome === 'ran' || reply?.outcome === 'empty') return 'Has run.';
  if (reply?.outcome === 'timeout' || reply?.outcome === 'failed') return 'The run failed.';
  return 'No result came back.';
}

/**
 * "Ask the pilot data" (AI4, ADR 0032): question → the SQL and its explanation → a person approves → it runs. Nothing
 * runs before "Run this query", and only the draft's id is sent: the server runs the SQL it stored. Every other outcome
 * is the server's own sentence. The weekly report beside it is fixed SQL, so it works with AI off.
 */
@Component({
  selector: 'th-data-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './data-screen.html',
  styleUrl: './data-screen.css',
})
export class DataScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  protected readonly max = MAX_CHARS;
  protected readonly weeks = WEEKS;
  protected readonly examples = EXAMPLES;
  protected readonly cellText = cellText;
  protected readonly columnTitle = columnTitle;

  /** The server's sentence when it cannot read the pilot data at all; the forms are then not drawn. */
  protected readonly notAvailable = signal<string | null>(null);

  protected readonly question = signal('');
  /** The question the draft on show answers: the box may already hold the next one. */
  protected readonly asked = signal('');
  protected readonly busy = signal<'ask' | 'run' | null>(null);
  protected readonly draft = signal<Draft | null>(null);
  protected readonly run = signal<Run | null>(null);
  /** What happened to the draft on show, in words; only a new draft goes back to "Not run yet." */
  protected readonly runState = signal(NOT_RUN);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);

  protected readonly length = computed(() => this.question().trim().length);
  protected readonly tooLong = computed(() => this.length() > MAX_CHARS);
  protected readonly canAsk = computed(() => !this.busy() && this.length() > 0 && !this.tooLong());
  /** The filled button is the next step: run the query on show, unless it has run or the question has changed. */
  protected readonly runNext = computed(
    () => !!this.draft() && this.runState() === NOT_RUN && this.question().trim() === this.asked(),
  );
  protected readonly ranOnce = computed(() => this.runState() !== NOT_RUN);
  protected readonly notes = computed(() => (this.run() ? resultNotes(this.run()!) : []));
  protected readonly numeric = computed(() => (this.run() ? numericColumns(this.run()!) : []));
  protected readonly rowCount = computed(() => {
    const n = this.run()?.rows.length ?? 0;
    return n === 1 ? '1 row' : `${n} rows`;
  });
  /** One short line for a screen reader, not the whole table. */
  protected readonly status = computed(() => {
    if (this.busy()) return this.busy() === 'ask' ? 'Writing the query…' : 'Running the query…';
    if (this.message()) return this.message()!.text;
    if (this.run()) return `Result ready: ${this.rowCount()}.`;
    return this.draft() ? 'The query is ready to read. It has not run.' : '';
  });

  protected readonly week = signal(WEEKS.length);
  protected readonly reportBusy = signal(false);
  protected readonly report = signal<Schemas['PilotWeekReport'] | null>(null);
  protected readonly reportMessage = signal<string | null>(null);
  protected readonly measures = computed(() => (this.report() ? reportRows(this.report()!) : []));

  constructor() {
    // No answer leaves the forms up: each request then says for itself what went wrong.
    this.#http
      .get<Schemas['DataStatus']>(`${API_BASE}/ai/data/status`)
      .pipe(takeUntilDestroyed())
      .subscribe({
        next: (s) => this.notAvailable.set(s.available ? null : s.message),
        error: () => undefined,
      });
  }

  protected value(e: Event): string {
    return (e.target as HTMLTextAreaElement | HTMLSelectElement).value;
  }

  /** Into the box only: the person still reads it and asks. */
  protected useExample(question: string): void {
    this.question.set(question);
    this.#host.querySelector('textarea')?.focus();
  }

  protected async ask(e: Event): Promise<void> {
    e.preventDefault();
    if (!this.canAsk()) return;
    const question = this.question().trim();
    this.draft.set(null);
    this.run.set(null);
    this.runState.set(NOT_RUN);
    this.asked.set(question);
    const reply = await this.#send(
      'ask',
      this.#http.post<Draft>(`${API_BASE}/ai/data/ask`, { question }),
    );
    if (!reply) return;
    if (reply.outcome === 'drafted') {
      this.draft.set(reply);
      this.#reveal('[data-query]');
    } else this.#say(reply.message, reply.outcome === 'cannot_answer');
  }

  protected async approve(): Promise<void> {
    const draftId = this.draft()?.draftId;
    if (!draftId || this.busy()) return;
    this.run.set(null);
    const reply = await this.#send(
      'run',
      this.#http.post<Run>(`${API_BASE}/ai/data/run`, { draftId }),
    );
    this.runState.set(runWord(reply));
    if (!reply) return;
    if (reply.outcome === 'ran') {
      this.run.set(reply);
      this.#reveal('[data-result]');
    } else this.#say(reply.message, reply.outcome === 'empty');
  }

  protected async showReport(e: Event): Promise<void> {
    e.preventDefault();
    if (this.reportBusy()) return;
    this.reportBusy.set(true);
    this.report.set(null);
    this.reportMessage.set(null);
    try {
      const reply = await firstValueFrom(
        this.#http.get<Report>(`${API_BASE}/ai/data/report`, { params: { week: this.week() } }),
      );
      this.report.set(reply.report);
      if (!reply.report) this.reportMessage.set(reply.message ?? UNREACHABLE);
    } catch (err) {
      this.reportMessage.set(failureText(err, SIGNED_OUT));
    } finally {
      this.reportBusy.set(false);
    }
  }

  #say(text: string | null, calm: boolean): void {
    this.message.set({ text: text ?? UNREACHABLE, tone: calm ? 'info' : 'warning' });
    this.#reveal('[data-message]');
  }

  /** The next step lands below the fold on a laptop: scroll just enough to show it. Focus stays on the button. */
  #reveal(selector: string): void {
    afterNextRender(
      () => this.#host.querySelector(selector)?.scrollIntoView?.({ block: 'nearest' }),
      { injector: this.#injector },
    );
  }

  /** One request at a time, so a late answer can never land under another question's query. */
  async #send<T>(kind: 'ask' | 'run', request: Observable<T>): Promise<T | null> {
    this.busy.set(kind);
    this.message.set(null);
    try {
      return await firstValueFrom(request);
    } catch (err) {
      this.#say(failureText(err, SIGNED_OUT), false);
      return null;
    } finally {
      this.busy.set(null);
    }
  }
}
