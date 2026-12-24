import { DatePipe } from '@angular/common';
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
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import {
  type Rule,
  type Version,
  type VersionList,
  accepted,
  compare,
  count,
  failures,
  labelFits,
  lessUrgent,
  limitName,
  markUntested,
} from './workbench-view';

/**
 * S12 rules workbench (ADR 0035). Rules change through fields, never as raw JSON. The golden cases run here in the browser
 * with the evaluator the tablets use; the server runs them again before it publishes, and a second person signs off.
 */
@Component({
  selector: 'th-workbench-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip, DatePipe],
  templateUrl: './workbench-screen.html',
  styleUrl: './workbench-screen.css',
})
export class WorkbenchScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  protected readonly limitName = limitName;
  protected readonly count = count;
  protected readonly lessUrgent = lessUrgent;

  protected readonly list = signal<VersionList | null>(null);
  protected readonly before = signal<Version | null>(null);
  protected readonly after = signal<Version | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);

  protected readonly draft = computed(() => this.list()?.draft ?? null);
  /** Everything the two selects offer: the open draft first, then the versions. */
  protected readonly choices = computed(() => {
    const l = this.list();
    const draft = l?.draft ? [{ id: l.draft.id, name: `Version ${l.draft.versionNo} draft` }] : [];
    return [
      ...draft,
      ...(l?.versions ?? []).map((v) => ({ id: v.id, name: `Version ${v.versionNo}` })),
    ];
  });
  protected readonly onDraft = computed(
    () => !!this.draft() && this.after()?.id === this.draft()!.id,
  );
  protected readonly editable = computed(
    () => this.onDraft() && this.draft()!.status === 'editing' && this.draft()!.mine,
  );
  protected readonly signs = computed(
    () => this.onDraft() && this.draft()!.status === 'submitted' && !this.draft()!.mine,
  );

  /** A sign-off is about the draft against the version it started from, so nothing else may be on show then. */
  protected readonly againstBase = computed(() => this.before()?.id === this.draft()?.basedOn);
  protected readonly changes = computed(() => {
    const [before, after] = [this.before(), this.after()];
    if (!before || !after) return [];
    const changes = compare(before, after);
    try {
      return markUntested(changes, before, after);
    } catch {
      return changes; // rules that cannot run: the golden cases say so
    }
  });
  protected readonly changed = computed(() => new Set(this.changes().map((c) => c.id)));
  /** Null when the rules cannot run at all: that is never "all green". */
  protected readonly red = computed(() => {
    try {
      return this.after() ? failures(this.after()!) : null;
    } catch {
      return null;
    }
  });
  protected readonly total = computed(() => this.after()?.cases.length ?? 0);
  protected readonly green = computed(() => this.total() > 0 && this.red()?.length === 0);
  protected readonly accepted = computed(() =>
    this.before() && this.after() ? accepted(this.before()!, this.after()!) : [],
  );

  protected readonly query = signal('');
  protected readonly rules = computed(() => {
    const q = this.query().trim().toLowerCase();
    const all = this.after()?.rules ?? [];
    return q ? all.filter((r) => `${r.label} ${r.section}`.toLowerCase().includes(q)) : all;
  });

  /** The rule whose form is open, with what is typed so far. */
  protected readonly rule = signal<Rule | null>(null);
  protected readonly values = signal<string[]>([]);
  protected readonly zone = signal<Rule['zone']>(null);
  protected readonly label = signal('');
  protected readonly reason = signal('');
  protected readonly missing = computed(() => {
    const rule = this.rule();
    if (!rule) return null;
    if (this.values().some((v) => v.trim() === '' || !(Number(v) >= 0)))
      return 'Each limit is a number.';
    const moved = rule.limits.filter((l, i) => l.value !== Number(this.values()[i]));
    if (!moved.length && this.zone() === rule.zone && this.label().trim() === rule.label)
      return 'Nothing is changed yet.';
    if (!labelFits(rule, this.label(), this.values().map(Number)))
      return 'The label must name the limits as they are now. The nurse reads it.';
    return this.reason().trim() ? null : 'Write the reason.';
  });

  /** The labels of rules, as a list to read. */
  protected names(ids: string[]): string {
    return ids.map((id) => this.after()!.rules.find((r) => r.id === id)?.label ?? id).join(', ');
  }

  protected readonly caseReason = signal('');
  protected readonly returnNote = signal('');
  /** Discard was pressed once and waits for the second press. */
  protected readonly discarding = signal(false);

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.error.set(null);
    try {
      const list = await this.#get<VersionList>('/rules/versions');
      const [newest, previous] = list.versions;
      const [before, after] = await Promise.all([
        this.#version(list.draft?.basedOn ?? (previous ?? newest).id),
        this.#version(list.draft?.id ?? newest.id),
      ]);
      this.list.set(list);
      this.before.set(before);
      this.after.set(after);
    } catch (e) {
      this.error.set(failure(e));
    }
  }

  protected async choose(side: 'before' | 'after', e: Event): Promise<void> {
    this.rule.set(null);
    try {
      (side === 'before' ? this.before : this.after).set(await this.#version(this.value(e)));
    } catch (error) {
      this.message.set({ text: failure(error), tone: 'warning' });
    }
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected edit(rule: Rule): void {
    this.message.set(null);
    this.rule.set(rule);
    this.values.set(rule.limits.map((l) => `${l.value}`));
    this.zone.set(rule.zone);
    this.label.set(rule.label);
    this.reason.set(rule.reason ?? '');
    this.#focus('#wb-form-title');
  }

  protected setValue(i: number, e: Event): void {
    this.values.update((v) => v.map((old, at) => (at === i ? this.value(e) : old)));
  }

  protected close(): void {
    const id = this.rule()?.id;
    this.rule.set(null);
    this.#focus(`[data-edit="${id}"]`);
  }

  protected async save(e: Event): Promise<void> {
    e.preventDefault();
    const rule = this.rule();
    if (!rule || this.missing()) return;
    const done = await this.#send('PUT', `/rules/draft/rules/${rule.id}`, 'Saved in the draft.', {
      limits: rule.limits.map((l, i) => ({ index: l.index, value: Number(this.values()[i]) })),
      ...(rule.effect === 'zone' ? { zone: this.zone() } : {}),
      label: this.label().trim(),
      reason: this.reason().trim(),
    });
    if (done) this.close();
  }

  protected async undo(id: string): Promise<void> {
    if (
      (await this.#send('DELETE', `/rules/draft/rules/${id}`, 'Change undone.')) &&
      this.rule()?.id === id
    )
      this.rule.set(null);
    this.#focus('#wb-message');
  }

  protected async accept(caseId: string): Promise<void> {
    if (!this.caseReason().trim()) return;
    const body = { reason: this.caseReason().trim(), revision: this.draft()!.revision };
    // Each case gets a reason of its own.
    if (await this.#send('PUT', `/rules/draft/cases/${caseId}`, 'New expected result saved.', body))
      this.caseReason.set('');
    this.#focus('#wb-message');
  }

  protected async start(): Promise<void> {
    await this.#send('POST', '/rules/draft', 'Draft started. Change a rule to begin.', {});
    this.#focus('#wb-message');
  }

  protected async discard(): Promise<void> {
    this.discarding.set(false);
    if (await this.#send('DELETE', '/rules/draft', 'Draft discarded.')) this.rule.set(null);
    this.#focus('#wb-message');
  }

  protected async submit(): Promise<void> {
    if (!this.changes().length || !this.green()) return;
    await this.#send('POST', '/rules/draft/submit', 'Sent. A second person must sign it off.', {});
    this.#focus('#wb-message');
  }

  protected async sign(decision: 'publish' | 'return'): Promise<void> {
    const note = this.returnNote().trim();
    if (decision === 'publish' ? !this.green() || !this.againstBase() : !note) return;
    const done = decision === 'publish' ? 'Published. No hospital uses it yet.' : 'Sent back.';
    const sent = await this.#send('POST', '/rules/draft/sign-off', done, {
      decision,
      note: note || null,
      draftId: this.draft()!.id,
      revision: this.draft()!.revision,
    });
    if (sent) this.returnNote.set('');
    this.#focus('#wb-message');
  }

  #get<T>(path: string): Promise<T> {
    return firstValueFrom(this.#http.get<T>(`${API_BASE}${path}`));
  }

  #version(id: string): Promise<Version> {
    return this.#get<Version>(`/rules/versions/${id}`);
  }

  async #send(method: string, path: string, done: string, body?: object): Promise<boolean> {
    if (this.busy()) return false;
    this.busy.set(true);
    this.message.set(null);
    try {
      await firstValueFrom(this.#http.request(method, `${API_BASE}${path}`, { body }));
      this.message.set({ text: done, tone: 'info' });
      return true;
    } catch (e) {
      this.message.set({ text: failure(e), tone: 'warning' });
      return false;
    } finally {
      await this.load(); // after a refusal too: another person may have changed the draft
      this.busy.set(false);
    }
  }

  #focus(selector: string): void {
    afterNextRender(() => this.#host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.#injector,
    });
  }
}

/** A refusal carries the server's own sentence. */
function failure(e: unknown): string {
  const { status, error } = e instanceof HttpErrorResponse ? e : { status: 0, error: null };
  if (status === 401 || error?.code === 'csrf') return 'Sign in again to use the rules workbench.';
  return status >= 400 && status < 500 && typeof error?.title === 'string'
    ? `${error.title}.`
    : 'The server did not answer. Check the connection and try again.';
}
