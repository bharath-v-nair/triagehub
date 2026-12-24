import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import { ChangeDetectionStrategy, Component, computed, inject, signal } from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import { keepFocus } from './focus';
import {
  type Answer,
  answerText,
  answersFor,
  checkLabel,
  dayTime,
  paperName,
  visitTime,
  doubtful,
  toApiValue,
  valueInput,
} from './research-view';

type SiteQuery = Schemas['SiteDataQueryList']['queries'][number];

/**
 * S14 at the site (ADR 0033): the study's questions about this site's visits, answered with a code or a checked value. The
 * token and the arrival time lead staff to the paper record. An answer never changes the patient's own record.
 */
@Component({
  selector: 'th-site-queries-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './site-queries-screen.html',
  styleUrl: './site-queries-screen.css',
})
export class SiteQueriesScreen {
  readonly #http = inject(HttpClient);
  readonly #focus = keepFocus();

  protected readonly checkLabel = checkLabel;
  protected readonly dayTime = dayTime;
  protected readonly paperName = paperName;
  protected readonly visitTime = visitTime;
  protected readonly doubtful = doubtful;
  protected readonly answerText = answerText;
  protected readonly answersFor = answersFor;

  protected readonly queries = signal<SiteQuery[] | null>(null);
  protected readonly current = signal<string | null>(null);
  protected readonly answer = signal<Answer | null>(null);
  protected readonly typed = signal('');
  protected readonly busy = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');

  protected readonly open = computed(
    () => this.queries()?.filter((q) => q.query.status === 'open') ?? [],
  );
  protected readonly sent = computed(
    () => this.queries()?.filter((q) => q.query.status === 'answered') ?? [],
  );
  protected readonly input = computed(() => {
    const query = this.open().find((q) => q.query.id === this.current())?.query;
    return query ? valueInput(query.field) : null;
  });
  protected readonly ready = computed(
    () => !!this.answer() && (this.answer() !== 'corrected' || !!this.typed().trim()),
  );

  constructor() {
    void this.#load();
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected start(id: string): void {
    this.current.set(id);
    this.answer.set(null);
    this.typed.set('');
    this.problem.set(null);
    this.done.set('');
    this.#focus.to('form [type="radio"]');
  }

  protected cancel(): void {
    this.#focus.to(`[data-answer="${this.current()}"]`);
    this.current.set(null);
  }

  protected choose(answer: Answer): void {
    this.answer.set(answer);
    if (answer !== 'corrected') this.typed.set('');
  }

  protected async save(e: Event, { query }: SiteQuery): Promise<void> {
    e.preventDefault();
    if (this.busy() || !this.ready()) return;
    this.busy.set(true);
    this.problem.set(null);
    try {
      await firstValueFrom(
        this.#http.post(`${API_BASE}/research/site-queries/${query.id}/answer`, {
          answer: this.answer(),
          value: this.answer() === 'corrected' ? toApiValue(query.field, this.typed()) : null,
        }),
      );
      this.current.set(null);
      this.done.set('Answer sent.');
      await this.#load();
    } catch (err) {
      // Somebody else was first: the list shows what is true now, with the reason above it.
      if (err instanceof HttpErrorResponse && err.status === 409) {
        this.current.set(null);
        await this.#load();
      }
      this.problem.set(failureText(err));
    } finally {
      this.busy.set(false);
      this.#focus.ifLost('[data-answer]', '#sq-open');
    }
  }

  async #load(): Promise<void> {
    try {
      const reply = await firstValueFrom(
        this.#http.get<Schemas['SiteDataQueryList']>(`${API_BASE}/research/site-queries`),
      );
      this.queries.set(reply.queries);
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }
}
