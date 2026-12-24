import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  inject,
  signal,
  viewChild,
} from '@angular/core';
import { RouterLink } from '@angular/router';
import { firstValueFrom } from 'rxjs';
import { API_BASE, type Schemas } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { dayTime, weekLabel } from '../research/research-view';
import {
  FINDINGS,
  HAZARDS,
  KINDS,
  QUESTIONS,
  STATUS,
  noteTitle,
  patient,
  sentence,
  trendRows,
  type CaseDetail,
  type Finding,
  type Kind,
  type Status,
  type Trend,
} from './safety';

type NoteKind = Schemas['WriteSafetyNote']['kind'];

/**
 * S13 safety review (ADR 0041): the cases on the left; on the right the trend, or the case that a reviewer reads, comments on
 * and closes. A case is a question about care that is over; patients who wait now are on the board.
 */
@Component({
  selector: 'th-safety-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, RouterLink],
  templateUrl: './safety-screen.html',
  styleUrl: './safety-screen.css',
})
export class SafetyScreen {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #injector = inject(Injector);

  protected readonly KINDS = KINDS;
  protected readonly STATUS = STATUS;
  protected readonly FINDINGS = FINDINGS;
  protected readonly HAZARDS = HAZARDS;
  protected readonly QUESTIONS = QUESTIONS;
  protected readonly dayTime = dayTime;
  protected readonly weekLabel = weekLabel;
  protected readonly noteTitle = noteTitle;
  protected readonly patient = patient;
  protected readonly sentence = sentence;
  protected readonly kinds = Object.keys(KINDS) as Kind[];
  protected readonly statuses = Object.keys(STATUS) as Status[];
  protected readonly findings = Object.keys(FINDINGS) as Finding[];
  protected readonly today = new Date().toLocaleDateString('en-CA', { timeZone: 'Asia/Kolkata' });

  protected readonly kind = signal<Kind | ''>('');
  protected readonly trendTitle = computed(() => {
    const kind = this.kind();
    return kind ? `${KINDS[kind]}: cases by week` : 'Safety cases by week, long delays left out';
  });
  protected readonly site = signal('');
  protected readonly status = signal<Status | ''>('');
  protected readonly list = signal<Schemas['SafetyCases'] | null>(null);
  protected readonly trend = signal<Trend | null>(null);
  /** The case asked for last: a slow answer to an earlier click must not replace it. */
  protected readonly wanted = signal<string | null>(null);
  protected readonly detail = signal<CaseDetail | null>(null);
  protected readonly reporting = signal(false);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');
  protected readonly busy = signal(false);
  /** What the reviewer is writing: it stays when someone else's note comes in between. */
  protected readonly draft = signal('');

  protected readonly open = computed(() => {
    const d = this.detail();
    return d && d.case.id === this.wanted() ? d : null;
  });
  /** The PI reads the cases, not a single patient's timeline (ADR 0042). */
  protected readonly architect = computed(
    () => !!this.#session.session()?.roles?.includes('ClinicalArchitect'),
  );
  protected readonly rows = computed(() => (this.trend() ? trendRows(this.trend()!) : []));
  protected readonly total = computed(() =>
    Object.entries(this.trend()?.notClosed ?? {}).reduce(
      (n, [kind, v]) => (kind === 'long_delay' ? n : n + v),
      0,
    ),
  );

  protected readonly heading = viewChild<ElementRef<HTMLElement>>('heading');
  /** Made once for each form, so sending the same report twice saves one. */
  #incidentId = '';

  constructor() {
    void this.load();
  }

  protected value(e: Event): string {
    return (e.target as HTMLSelectElement).value;
  }

  protected choose(kind: string, site: string, status: string): void {
    this.kind.set(kind as Kind | '');
    this.site.set(site);
    this.status.set(status as Status | '');
    this.list.set(null);
    this.trend.set(null);
    void this.load();
  }

  protected async load(): Promise<void> {
    const [kind, site, status] = [this.kind(), this.site(), this.status()];
    const current = () => kind === this.kind() && site === this.site() && status === this.status();
    try {
      const [list, trend] = await Promise.all([
        firstValueFrom(
          this.#http.get<Schemas['SafetyCases']>(`${API_BASE}/safety/cases`, {
            params: { ...(kind && { kind }), ...(site && { site }), ...(status && { status }) },
          }),
        ),
        firstValueFrom(
          this.#http.get<Trend>(`${API_BASE}/safety/trend`, {
            params: { ...(kind && { kind }), ...(site && { site }) },
          }),
        ),
      ]);
      if (!current()) return;
      this.list.set(list);
      this.trend.set(trend);
      this.problem.set(null);
    } catch (e) {
      if (current()) this.problem.set(failureText(e));
    }
  }

  protected async older(): Promise<void> {
    const list = this.list();
    const last = list?.cases.at(-1);
    if (!list || !last || this.busy()) return;
    const [kind, site, status] = [this.kind(), this.site(), this.status()];
    this.busy.set(true);
    try {
      const next = await firstValueFrom(
        this.#http.get<Schemas['SafetyCases']>(`${API_BASE}/safety/cases`, {
          params: {
            ...(kind && { kind }),
            ...(site && { site }),
            ...(status && { status }),
            after: last.id,
          },
        }),
      );
      // Another choice or a fresh list has taken its place.
      if (this.list() === list)
        this.list.set({ more: next.more, cases: [...list.cases, ...next.cases] });
    } catch (e) {
      if (this.list() === list) this.problem.set(failureText(e));
    } finally {
      this.busy.set(false);
    }
  }

  protected async show(id: string): Promise<void> {
    if (id !== this.wanted()) this.draft.set('');
    this.wanted.set(id);
    this.reporting.set(false);
    this.problem.set(null);
    this.done.set('');
    await this.#read(id);
    // The heading of the case is drawn after this answer.
    afterNextRender(() => this.heading()?.nativeElement.focus(), { injector: this.#injector });
  }

  protected close(): void {
    this.wanted.set(null);
    this.reporting.set(false);
    this.problem.set(null);
  }

  protected startReport(): void {
    this.wanted.set(null);
    this.done.set('');
    this.problem.set(null);
    this.#incidentId = crypto.randomUUID();
    this.reporting.set(true);
  }

  protected async note(kind: NoteKind, text: string, finding = ''): Promise<void> {
    const open = this.open();
    if (!open || this.busy()) return;
    if (kind !== 'reviewing' && !text.trim()) {
      this.problem.set('Write what you found first.');
      return;
    }
    if (kind === 'closed' && !finding) {
      this.problem.set('Choose a finding before you close the case.');
      return;
    }
    const id = open.case.id;
    const body: Schemas['WriteSafetyNote'] = {
      kind,
      after: open.notes.at(-1)?.id ?? null,
      ...(text.trim() ? { text: text.trim() } : {}),
      ...(kind === 'closed' ? { finding: finding as Finding } : {}),
    };
    const saved = await this.#send(`${API_BASE}/safety/cases/${id}/notes`, body, () => id);
    if (!saved) return;
    this.draft.set('');
    if (this.wanted() === id) this.done.set('Saved');
    await Promise.all([this.#read(id), this.load()]);
  }

  protected async report(siteCode: string, hazard: string, day: string, text: string) {
    if (!siteCode || !hazard || !day || !text.trim()) {
      this.problem.set('Fill in the hospital, the hazard, the day and what happened.');
      return;
    }
    const id = this.#incidentId;
    const body = { id, siteCode, hazard, day, text: text.trim() };
    if (!(await this.#send(`${API_BASE}/safety/cases`, body, () => null))) return;
    await Promise.all([this.show(id), this.load()]);
    this.done.set('Incident saved');
  }

  async #send(url: string, body: object, forCase: () => string | null): Promise<boolean> {
    this.busy.set(true);
    this.problem.set(null);
    this.done.set('');
    try {
      await firstValueFrom(this.#http.post(url, body));
      return true;
    } catch (e) {
      const id = forCase();
      if (this.wanted() !== id) return false;
      this.problem.set(failureText(e));
      if (id && e instanceof HttpErrorResponse && e.error?.code === 'case_changed')
        await this.#read(id);
      return false;
    } finally {
      this.busy.set(false);
    }
  }

  async #read(id: string): Promise<void> {
    try {
      const detail = await firstValueFrom(
        this.#http.get<CaseDetail>(`${API_BASE}/safety/cases/${id}`),
      );
      if (this.wanted() === id) this.detail.set(detail);
    } catch (e) {
      if (this.wanted() === id) this.problem.set(failureText(e));
    }
  }
}
