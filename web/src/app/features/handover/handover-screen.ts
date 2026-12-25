import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  computed,
  effect,
  inject,
  signal,
  untracked,
} from '@angular/core';
import { Subject, firstValueFrom, takeUntil } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { failureText } from '../../core/api/failure';
import { uuidv7 } from '../../core/ids/uuidv7';
import { SessionService } from '../../core/session/session.service';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { keepFocus } from '../research/focus';
import { dayTime } from '../research/research-view';
import { HandoverPatient } from './handover-patient';
import { HandoverWork } from './handover-work';
import {
  AREAS,
  type Draft,
  EMPTY,
  type Entry,
  type Latest,
  type Run,
  approval,
  areaNames,
  entryProblem,
  rebase,
  reviews,
  shortTime,
  storedEntry,
  withRun,
} from './handover-view';

/**
 * S23 shift handover (ADR 0044): the sheet that code fills from the records, sentences that the assistant picks from the
 * notes and a person ticks, and what the person adds. Nothing is stored before "Approve".
 */
@Component({
  selector: 'th-handover-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip, HandoverPatient],
  templateUrl: './handover-screen.html',
  styleUrl: './handover-screen.css',
  host: { '(window:beforeunload)': 'keepPage($event)' },
})
export class HandoverScreen {
  readonly #http = inject(HttpClient);
  readonly #session = inject(SessionService);
  readonly #work = inject(HandoverWork);
  readonly #focus = keepFocus();
  /** Counts what was opened, so a late answer never lands on a newer sheet or on another person's. */
  #asked = 0;
  /** Ends the run on its way, here and on the server. */
  readonly #stop = new Subject<void>();
  /** The same approval sent again (no answer came back) keeps its key, so it is stored once. */
  #sent = { body: '', key: '' };

  protected readonly areas = AREAS;
  protected readonly areaNames = areaNames;
  protected readonly dayTime = dayTime;
  protected readonly shortTime = shortTime;
  protected readonly storedEntry = storedEntry;
  protected readonly empty = EMPTY;

  protected readonly view = signal<'new' | 'last'>('new');
  protected readonly draft = this.#work.draft;
  protected readonly latest = signal<Latest | null>(null);
  protected readonly entries = this.#work.entries;
  protected readonly closedLeft = this.#work.closedLeft;
  protected readonly changed = this.#work.changed;
  protected readonly lost = this.#work.lost;
  protected readonly loading = signal(false);
  protected readonly sending = signal(false);
  protected readonly picking = signal<{ at: number; of: number } | null>(null);
  protected readonly problem = signal<string | null>(null);
  protected readonly done = signal('');
  /** Why the assistant is not offered any more, in words. The sheet is complete without it. */
  protected readonly noAssistant = signal('');

  protected readonly patients = computed(() => this.draft()?.patients ?? []);
  protected readonly blocked = computed(() => [...this.entries().values()].some(entryProblem));
  protected readonly unpicked = computed(() =>
    this.patients().filter(
      (p) => !this.entries().get(p.arrivalId)?.read && p.facts.some((f) => f.freeText),
    ),
  );

  /** Sentences that will not be handed over, because nobody ticked them. */
  protected readonly unticked = computed(
    () => [...this.entries().values()].flatMap((e) => e.lines).filter((l) => !l.kept).length,
  );

  constructor() {
    inject(DestroyRef).onDestroy(() => this.stop());
    // Another person on this device never goes on with, or approves, what the last one typed.
    effect(() => {
      const staff = this.#session.staffId();
      untracked(() => {
        if (!staff) return this.stop(); // locked: the work waits for its owner
        if (this.#work.owner !== staff) this.#reset(staff);
        void this.load();
      });
    });
  }

  /** Asked before the person leaves the page; a lock or a sign-out does not ask. */
  mayLeave(): boolean {
    const leave =
      !this.#work.started() ||
      confirm('This handover is not approved. Leave it and lose what you added?');
    if (leave) this.#work.clear();
    return leave;
  }

  protected keepPage(e: BeforeUnloadEvent): void {
    if (this.#work.started()) e.preventDefault();
  }

  protected jump(p: { arrivalId: string }): void {
    const name = document.getElementById(`name-${p.arrivalId}`);
    name?.scrollIntoView({ block: 'start' });
    name?.focus({ preventScroll: true });
  }

  protected isLate(p: { toDo: readonly { late: boolean }[] }): boolean {
    return p.toDo.some((t) => t.late);
  }

  protected entryOf(id: string): Entry {
    return this.entries().get(id) ?? EMPTY;
  }

  protected change(id: string, apply: (entry: Entry) => Entry): void {
    this.entries.update((all) => new Map(all).set(id, apply(all.get(id) ?? EMPTY)));
  }

  protected toggleLeft(id: string): void {
    this.closedLeft.update((all) =>
      all.includes(id) ? all.filter((c) => c !== id) : [...all, id],
    );
  }

  protected isOn(area: string): boolean {
    return !!this.draft()?.areas.includes(area);
  }

  /** "All areas" stands alone; with none left it is all again. */
  protected toggleArea(area: string): void {
    if (this.loading()) return;
    const on = this.draft()?.areas ?? [];
    const next =
      area === 'all' ? [] : on.includes(area) ? on.filter((a) => a !== area) : [...on, area];
    void this.load(next.filter((a) => a !== 'all').join(',') || 'all');
  }

  protected async show(view: 'new' | 'last', areas = this.draft()?.areas): Promise<void> {
    this.view.set(view);
    this.problem.set(null);
    this.done.set('');
    if (view === 'new') {
      if (!this.draft()) await this.load();
      return;
    }
    this.stop();
    const asked = ++this.#asked;
    this.latest.set(null);
    this.loading.set(true);
    try {
      const params = areas ? { areas: areas.join(',') } : undefined;
      const latest = await firstValueFrom(
        this.#http.get<Latest>(`${API_BASE}/handover/latest`, { params }),
      );
      if (asked === this.#asked) this.latest.set(latest);
    } catch (err) {
      if (asked !== this.#asked) return;
      if (err instanceof HttpErrorResponse && err.status === 404)
        this.latest.set({ sheets: [], uncovered: [] });
      else this.problem.set(failureText(err));
    } finally {
      if (asked === this.#asked) this.loading.set(false);
    }
  }

  /** The sheet as the records are now. What the person typed is carried over to it. */
  protected async load(areas = this.draft()?.areas.join(',')): Promise<boolean> {
    this.stop();
    const asked = ++this.#asked;
    this.problem.set(null);
    this.loading.set(true);
    try {
      const draft = await firstValueFrom(
        this.#http.get<Draft>(`${API_BASE}/handover/draft`, {
          params: areas ? { areas } : undefined,
        }),
      );
      if (asked !== this.#asked) return false;
      const old = this.draft();
      if (old) {
        const moved = rebase(old, draft, this.entries());
        const same = old.areas.join() === draft.areas.join();
        this.entries.set(moved.entries);
        this.changed.update((c) => (same ? new Set([...c, ...moved.changed]) : c));
        // Another area hides patients on purpose: then only what the person had there is worth a word.
        this.lost.update((l) => [
          ...l,
          ...moved.lost.filter((m) => same || m.includes('You had:')),
        ]);
        this.closedLeft.update((ids) => ids.filter((id) => draft.left.some((l) => l.id === id)));
      }
      this.draft.set(draft);
      return true;
    } catch (err) {
      if (asked === this.#asked) this.problem.set(failureText(err));
      return false;
    } finally {
      if (asked === this.#asked) this.loading.set(false);
    }
  }

  protected stop(): void {
    this.#stop.next();
    if (this.picking()) this.#focus.ifLost('#ho-title');
    this.picking.set(null);
  }

  /** One patient after the other: the server lets a person have one run at a time. */
  protected async pick(): Promise<void> {
    const todo = this.unpicked();
    for (const [i, p] of todo.entries()) {
      this.picking.set({ at: i + 1, of: todo.length });
      let run: Run | null;
      try {
        run = await firstValueFrom(
          this.#http
            .post<Run>(`${API_BASE}/handover/patients/${p.arrivalId}/lines`, {})
            .pipe(takeUntil(this.#stop)),
          { defaultValue: null },
        );
      } catch (err) {
        if (err instanceof HttpErrorResponse && err.status === 404) continue; // has left: the approval will say so
        this.problem.set(failureText(err));
        break;
      }
      if (!run) return; // stopped
      if (run.outcome === 'off' || run.outcome === 'over_budget') {
        this.noAssistant.set(
          run.outcome === 'off'
            ? 'The assistant is off here. The sheet is complete without it.'
            : 'The assistant has reached its limit for today. The sheet is complete without it.',
        );
        break;
      }
      this.change(p.arrivalId, (entry) => withRun(entry, run));
    }
    this.picking.set(null);
    this.#focus.ifLost('#ho-title');
  }

  protected async approve(): Promise<void> {
    const draft = this.draft();
    if (!draft || this.sending() || this.loading() || this.blocked()) return;
    this.stop();
    this.problem.set(null);
    const body = approval(draft, this.entries(), this.closedLeft());
    const text = JSON.stringify(body);
    if (this.#sent.body !== text) this.#sent = { body: text, key: uuidv7() };
    const entries = [...this.entries().values()];
    const asked = ++this.#asked; // a run still on its way is for the old sheet
    this.sending.set(true);
    try {
      await firstValueFrom(
        this.#http.post(`${API_BASE}/handover/approve`, body, {
          headers: { 'Idempotency-Key': this.#sent.key },
        }),
      );
    } catch (err) {
      if (asked !== this.#asked) return;
      if (err instanceof HttpErrorResponse && err.error?.code === 'records_changed') {
        if (await this.load()) {
          this.problem.set(
            'A record changed, so this is not approved yet. What you added is still here. Look at the patients marked “Changed”, then approve again.',
          );
          this.#focus.to('#ho-problem');
        }
      } else {
        this.problem.set(failureText(err));
        this.#focus.to('#ho-problem');
      }
      return;
    } finally {
      this.sending.set(false);
    }
    for (const r of reviews(entries)) {
      // The ledger only counts how good the sentences are: a lost row never disturbs the handover.
      this.#http
        .post(
          `${API_BASE}/ai/calls/${r.callId}/reviews`,
          { fields: r.fields },
          { headers: { 'Idempotency-Key': uuidv7() } },
        )
        .subscribe({ error: () => undefined });
    }
    if (asked !== this.#asked) return;
    this.#reset(this.#work.owner);
    await this.show('last', draft.areas);
    this.done.set('Handover approved.');
    this.#focus.to('#ho-title');
  }

  #reset(owner: string | null): void {
    this.stop();
    this.#asked++;
    this.view.set('new');
    this.#work.clear(owner);
    this.latest.set(null);
    this.problem.set(null);
    this.done.set('');
    this.noAssistant.set('');
  }
}
