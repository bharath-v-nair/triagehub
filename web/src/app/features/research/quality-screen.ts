import { HttpClient } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  inject,
  signal,
} from '@angular/core';
import { type Observable, firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import {
  type DataQuality,
  type DataQuery,
  answerText,
  checkLabel,
  dayTime,
  doubtful,
  matrix,
  shortId,
  suggestedQuestion,
  weekLabel,
} from './research-view';

type Findings = Schemas['QualityFindings'];

const PAGE = 100;
const POLL_MS = 3000;
const STATUS = { open: 'With the site', answered: 'Answered', closed: 'Closed' } as const;

/**
 * S14 data quality for the analyst (ADR 0033): what the checks find by site, the records behind a number, a question to the
 * site about one of them, and the site's answer to accept or send back. Pseudonymous records only.
 */
@Component({
  selector: 'th-quality-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './quality-screen.html',
  styleUrl: './quality-screen.css',
})
export class QualityScreen {
  readonly #http = inject(HttpClient);
  #gone = false;

  protected readonly STATUS = STATUS;
  protected readonly checkLabel = checkLabel;
  protected readonly dayTime = dayTime;
  protected readonly weekLabel = weekLabel;
  protected readonly shortId = shortId;
  protected readonly doubtful = doubtful;
  protected readonly answerText = answerText;
  protected readonly count = (n: number) => n.toLocaleString('en-IN');

  protected readonly view = signal<'checks' | 'queries'>('checks');
  protected readonly quality = signal<DataQuality | null>(null);
  protected readonly queries = signal<DataQuery[]>([]);
  protected readonly week = signal<string | null>(null);
  protected readonly selected = signal<{ check: string; siteId: string | null } | null>(null);
  protected readonly findings = signal<Findings | null>(null);
  /** The record (a finding) or the query (sent back) that a question is being written for. */
  protected readonly asking = signal<string | null>(null);
  protected readonly question = signal('');
  protected readonly busy = signal(false);
  protected readonly refreshing = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');

  protected readonly weeks = computed(() =>
    [...new Set(this.quality()?.totals.map((t) => t.weekStart))].sort().reverse(),
  );
  protected readonly matrix = computed(() => {
    const q = this.quality();
    return q && matrix(q, this.week());
  });
  protected readonly toReview = computed(
    () => this.queries().filter((q) => q.status === 'answered').length,
  );
  protected readonly unfinished = computed(
    () =>
      new Set(
        this.queries()
          .filter((q) => q.status !== 'closed')
          .map((q) => `${q.researchId}|${q.check}`),
      ),
  );
  protected readonly field = computed(
    () => this.quality()?.checks.find((c) => c.code === this.selected()?.check)?.field ?? '',
  );
  protected readonly pages = computed(() => Math.ceil((this.findings()?.total ?? 0) / PAGE));

  constructor() {
    inject(DestroyRef).onDestroy(() => (this.#gone = true));
    void this.#load();
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected site(id: string): string {
    return this.quality()?.sites.find((s) => s.siteId === id)?.code ?? '';
  }

  /** A quiet tint that grows with the count, so the worst cell is seen first; the number says the same. */
  protected heat(count: number): string {
    return `${Math.round(4 + (14 * count) / this.matrix()!.max)}%`;
  }

  protected isSelected(check: string, siteId: string | null): boolean {
    const s = this.selected();
    return s?.check === check && s.siteId === siteId;
  }

  protected setWeek(week: string): void {
    this.week.set(week || null);
    if (this.selected()) void this.#findings(1);
  }

  protected select(check: string, siteId: string | null): void {
    this.selected.set({ check, siteId });
    this.findings.set(null);
    void this.#findings(1);
  }

  protected page(step: number): void {
    void this.#findings(this.findings()!.page + step);
  }

  protected write(id: string, question: string): void {
    this.asking.set(id);
    this.question.set(question);
  }

  protected suggest(): string {
    return suggestedQuestion(this.selected()!.check);
  }

  protected async ask(e: Event, researchId: string): Promise<void> {
    e.preventDefault();
    await this.#send(
      this.#http.post(`${API_BASE}/research/queries`, {
        researchId,
        check: this.selected()!.check,
        question: this.question().trim(),
      }),
      'Question sent to the site.',
    );
  }

  protected async sendBack(e: Event, id: string): Promise<void> {
    e.preventDefault();
    await this.#send(
      this.#http.post(`${API_BASE}/research/queries/${id}/return`, {
        question: this.question().trim(),
      }),
      'Sent back to the site.',
    );
  }

  protected async accept(id: string): Promise<void> {
    await this.#send(
      this.#http.post(`${API_BASE}/research/queries/${id}/close`, null),
      'Answer accepted. The study data is updated.',
    );
  }

  protected async refresh(): Promise<void> {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.problem.set(null);
    try {
      let copy = await firstValueFrom(
        this.#http.post<Schemas['ReportingCopy']>(`${API_BASE}/research/copy/refresh`, null),
      );
      while (copy.refreshing && !this.#gone) {
        await new Promise((next) => setTimeout(next, POLL_MS));
        copy = await firstValueFrom(
          this.#http.get<Schemas['ReportingCopy']>(`${API_BASE}/research/copy`),
        );
      }
      await this.#load();
      this.done.set('The study data is up to date.');
    } catch (err) {
      this.problem.set(failureText(err));
    } finally {
      this.refreshing.set(false);
    }
  }

  async #load(): Promise<void> {
    try {
      const [quality, queries] = await Promise.all([
        firstValueFrom(this.#http.get<DataQuality>(`${API_BASE}/research/quality`)),
        firstValueFrom(this.#http.get<Schemas['DataQueryList']>(`${API_BASE}/research/queries`)),
      ]);
      this.quality.set(quality);
      this.queries.set(queries.queries);
    } catch (err) {
      this.problem.set(failureText(err));
    }
    if (this.selected()) await this.#findings(this.findings()?.page ?? 1);
  }

  async #findings(page: number): Promise<void> {
    const { check, siteId } = this.selected()!;
    const week = this.week();
    const params = { check, page, ...(siteId && { siteId }), ...(week && { week }) };
    this.asking.set(null);
    try {
      const reply = await firstValueFrom(
        this.#http.get<Findings>(`${API_BASE}/research/quality/findings`, { params }),
      );
      // A slower, older answer must not land under another number.
      if (this.isSelected(check, siteId) && this.week() === week) this.findings.set(reply);
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }

  async #send(request: Observable<unknown>, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set(null);
    this.done.set('');
    try {
      await firstValueFrom(request);
      this.asking.set(null);
      this.done.set(done);
      await this.#load();
    } catch (err) {
      this.problem.set(failureText(err));
    } finally {
      this.busy.set(false);
    }
  }
}
