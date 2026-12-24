import { HttpClient, HttpErrorResponse } from '@angular/common/http';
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
import { keepFocus } from './focus';
import {
  type DataQuality,
  type DataQuery,
  answerText,
  checkLabel,
  dayTime,
  visitTime,
  doubtful,
  matrix,
  shortId,
  suggestedQuestion,
  weekLabel,
  when,
} from './research-view';

type Findings = Schemas['QualityFindings'];

const PAGE = 100;
const POLL_MS = 3000;
/** At this width the records open under the table (quality-screen.css). */
const NARROW = '(max-width: 1180px)';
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
  readonly #focus = keepFocus();
  #gone = false;

  protected readonly STATUS = STATUS;
  protected readonly checkLabel = checkLabel;
  protected readonly dayTime = dayTime;
  protected readonly visitTime = visitTime;
  protected readonly weekLabel = weekLabel;
  protected readonly shortId = shortId;
  protected readonly doubtful = doubtful;
  protected readonly answerText = answerText;
  protected readonly when = when;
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

  /** A tint that grows with the share of the site's visits, so a busy site is not always the darkest. */
  protected heat(count: number, visits: number): string {
    return `${Math.round(4 + (26 * count) / visits / this.matrix()!.maxShare)}%`;
  }

  protected isSelected(check: string, siteId: string | null): boolean {
    const s = this.selected();
    return s?.check === check && s.siteId === siteId;
  }

  protected setWeek(week: string): void {
    this.week.set(week || null);
    if (this.selected()) this.#show(1);
  }

  protected select(check: string, siteId: string | null): void {
    this.selected.set({ check, siteId });
    this.#show(1);
    if (matchMedia(NARROW).matches) this.#focus.to('#qs-records');
  }

  protected page(step: number): void {
    this.#show(this.findings()!.page + step);
    this.#focus.to('#qs-records');
  }

  /** What a person asked to see: nothing of the last list, its warning or its half-written question stays. */
  #show(page: number): void {
    this.findings.set(null);
    this.asking.set(null);
    this.problem.set(null);
    void this.#findings(page);
  }

  protected write(id: string, question: string): void {
    this.asking.set(id);
    this.question.set(question);
    this.#focus.to('.ask textarea');
  }

  protected cancel(): void {
    this.#focus.to(`[data-ask="${this.asking()}"]`);
    this.asking.set(null);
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
      researchId,
      'Question sent to the site.',
    );
  }

  protected async sendBack(e: Event, id: string): Promise<void> {
    e.preventDefault();
    await this.#send(
      this.#http.post(`${API_BASE}/research/queries/${id}/return`, {
        question: this.question().trim(),
      }),
      id,
      'Sent back to the site.',
    );
  }

  protected async accept(id: string): Promise<void> {
    await this.#send(
      this.#http.post(`${API_BASE}/research/queries/${id}/close`, null),
      id,
      'Answer accepted. The study data is updated.',
    );
  }

  protected async refresh(): Promise<void> {
    if (this.refreshing()) return;
    this.refreshing.set(true);
    this.problem.set(null);
    this.done.set('');
    const before = this.quality()?.refreshedAt;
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
      const loaded = await this.#load();
      if (copy.refreshedAt === before)
        this.problem.set('The refresh did not finish. These are the numbers from before it.');
      else if (loaded) this.done.set('The study data is up to date.');
    } catch (err) {
      this.problem.set(failureText(err));
    } finally {
      this.refreshing.set(false);
    }
  }

  async #load(): Promise<boolean> {
    let loaded = true;
    try {
      const [quality, queries] = await Promise.all([
        firstValueFrom(this.#http.get<DataQuality>(`${API_BASE}/research/quality`)),
        firstValueFrom(this.#http.get<Schemas['DataQueryList']>(`${API_BASE}/research/queries`)),
      ]);
      this.quality.set(quality);
      this.queries.set(queries.queries);
    } catch (err) {
      loaded = false;
      this.problem.set(failureText(err));
    }
    if (this.selected()) await this.#findings(this.findings()?.page ?? 1);
    return loaded;
  }

  async #findings(page: number): Promise<void> {
    const { check, siteId } = this.selected()!;
    const week = this.week();
    const params = { check, page, ...(siteId && { siteId }), ...(week && { week }) };
    try {
      const reply = await firstValueFrom(
        this.#http.get<Findings>(`${API_BASE}/research/quality/findings`, { params }),
      );
      // A slower, older answer must not land under another number.
      if (!this.isSelected(check, siteId) || this.week() !== week) return;
      // The last record of the last page was settled: show the page before it.
      const last = Math.ceil(reply.total / PAGE);
      if (last > 0 && page > last) return await this.#findings(last);
      this.findings.set(reply);
    } catch (err) {
      this.problem.set(failureText(err));
    }
  }

  async #send(request: Observable<unknown>, id: string, done: string): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.problem.set(null);
    this.done.set('');
    try {
      await firstValueFrom(request);
      this.#settled(id);
      this.done.set(done);
      await this.#load();
    } catch (err) {
      // Somebody else was first: show what is true now, with the reason.
      if (err instanceof HttpErrorResponse && err.status === 409) {
        this.#settled(id);
        await this.#load();
      }
      this.problem.set(failureText(err));
    } finally {
      this.busy.set(false);
      this.#focus.ifLost('[data-ask]', '#qs-records', '.views [aria-pressed="true"]');
    }
  }

  /** Closes the form of this record or query only; a question being written for another one stays. */
  #settled(id: string): void {
    if (this.asking() === id) this.asking.set(null);
  }
}
