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
  protected readonly message = signal<{
    siteId: string;
    text: string;
    tone: 'info' | 'warning';
  } | null>(null);
  protected readonly busy = signal(false);
  protected readonly sites = computed(() => inOrder(this.data()?.sites ?? []));
  protected readonly waiting = computed(() => this.sites().filter((s) => !s.switchedOn));
  protected readonly complete = computed(
    () => this.waiting().filter((s) => s.facts.every((f) => f.ok)).length,
  );
  /** The hospital whose note form is open: "ready" with a fact open needs a note, "not ready" may have one. */
  protected readonly noting = signal<{ siteId: string; ready: boolean } | null>(null);
  /** What was typed, per hospital and answer: opening the form of another hospital loses nothing. */
  readonly #notes = signal<Readonly<Record<string, string>>>({});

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
    this.ask(s, true);
  }

  protected ask(s: SiteReadiness, ready: boolean): void {
    if (this.busy()) return;
    this.noting.set({ siteId: s.siteId, ready });
    this.#focus('#rd-note');
  }

  protected note(s: SiteReadiness, ready: boolean): string {
    return this.#notes()[`${s.siteId} ${ready}`] ?? '';
  }

  protected type(s: SiteReadiness, ready: boolean, text: string): void {
    this.#notes.update((all) => ({ ...all, [`${s.siteId} ${ready}`]: text }));
  }

  protected cancel(s: SiteReadiness, ready: boolean): void {
    this.type(s, ready, '');
    this.noting.set(null);
    this.#focus(`[data-${ready ? 'ready' : 'not-ready'}="${s.code}"]`);
  }

  protected submit(e: Event, s: SiteReadiness, ready: boolean): void {
    e.preventDefault();
    const note = this.note(s, ready).trim();
    if (note || !ready) void this.record(s, ready, note || null);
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
      if (this.noting()?.siteId === s.siteId) this.noting.set(null);
      this.type(s, ready, '');
      this.message.set({
        siteId: s.siteId,
        text: `${s.code}: recorded as ${ready ? 'ready' : 'not ready'}.`,
        tone: 'info',
      });
    } catch (e) {
      this.message.set({ siteId: s.siteId, text: failure(e), tone: 'warning' });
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
