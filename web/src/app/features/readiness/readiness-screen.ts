import { DatePipe } from '@angular/common';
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
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { Icon } from '../../ui/icon';
import {
  FACTS,
  type Readiness,
  type SiteReadiness,
  dayText,
  factSummary,
  inOrder,
  openFacts,
  outOfDate,
} from './readiness';

/** Work on this screen keeps the session alive (ADR 0015 B5). */
const BY_PERSON = { headers: { 'X-User-Activity': '1' } };

/** S17 site readiness (ADR 0043): what each hospital still lacks before its switch day, and who recorded it as ready. */
@Component({
  selector: 'th-readiness-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, Icon],
  templateUrl: './readiness-screen.html',
  styleUrl: './readiness-screen.css',
})
export class ReadinessScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  protected readonly names = FACTS;
  protected readonly summary = factSummary;
  protected readonly open = openFacts;
  protected readonly stale = outOfDate;
  protected readonly day = dayText;

  protected readonly data = signal<Readiness | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);
  protected readonly busy = signal(false);
  protected readonly sites = computed(() => inOrder(this.data()?.sites ?? []));
  protected readonly waiting = computed(() => this.sites().filter((s) => !s.switchedOn));
  protected readonly complete = computed(
    () => this.waiting().filter((s) => s.facts.every((f) => f.ok)).length,
  );
  /** The hospital whose "record as ready" form is open, because a fact is open and a note is needed. */
  protected readonly noting = signal<string | null>(null);
  protected readonly note = signal('');

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.data.set(
        await firstValueFrom(this.#http.get<Readiness>(`${API_BASE}/trial/readiness`, BY_PERSON)),
      );
    } catch (e) {
      this.loadError.set(failure(e));
    }
  }

  protected value(e: Event): string {
    return (e.target as HTMLTextAreaElement).value;
  }

  protected ready(s: SiteReadiness): void {
    if (openFacts(s).length === 0) {
      void this.record(s, true, null);
      return;
    }
    this.note.set('');
    this.noting.set(s.siteId);
    this.#focus('#rd-note');
  }

  protected cancel(s: SiteReadiness): void {
    this.noting.set(null);
    this.#focus(`[data-ready="${s.code}"]`);
  }

  protected submit(e: Event, s: SiteReadiness): void {
    e.preventDefault();
    const note = this.note().trim();
    if (note) void this.record(s, true, note);
  }

  /** The note is an argument, so one typed for another hospital can never end up in this one's permanent record. */
  protected async record(s: SiteReadiness, ready: boolean, note: string | null): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    this.message.set(null);
    try {
      await firstValueFrom(
        this.#http.post(`${API_BASE}/trial/readiness/${s.siteId}`, { ready, note }, BY_PERSON),
      );
      // A note that is being typed for another hospital stays open.
      if (this.noting() === s.siteId) this.noting.set(null);
      this.message.set({
        text: `${s.code}: recorded as ${ready ? 'ready' : 'not ready'}.`,
        tone: 'info',
      });
    } catch (e) {
      this.message.set({ text: failure(e), tone: 'warning' });
    }
    await this.load();
    this.busy.set(false);
    this.#focus('#rd-message');
  }

  #focus(selector: string): void {
    afterNextRender(() => this.#host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.#injector,
    });
  }
}

/** A refusal carries the server's own sentence. */
const failure = (e: unknown): string => failureText(e).replace(/[^.]$/, '$&.');
