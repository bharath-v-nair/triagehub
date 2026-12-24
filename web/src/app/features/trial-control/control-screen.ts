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
import {
  type Change,
  type Control,
  REASONS,
  type Reason,
  type SiteSwitch,
  addDays,
  changeText,
  dayText,
  driftText,
  reasonLabel,
  stateLabel,
  timeline,
} from './control-view';

const UNREACHABLE = 'The server did not answer. Check the connection and try again.';

/**
 * S11 trial control (ADR 0034). The locked plan has no edit: a person asks for a new planned date or records the actual
 * switch, and a second person approves. The screen shows the server's state only, so an asked change moves nothing here.
 */
@Component({
  selector: 'th-control-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, DatePipe],
  templateUrl: './control-screen.html',
  styleUrl: './control-screen.css',
})
export class ControlScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  protected readonly dayText = dayText;
  protected readonly driftText = driftText;
  protected readonly stateLabel = stateLabel;
  protected readonly reasonLabel = reasonLabel;
  protected readonly changeText = changeText;

  protected readonly data = signal<Control | null>(null);
  protected readonly loadError = signal<string | null>(null);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);

  protected readonly line = computed(() => (this.data() ? timeline(this.data()!) : null));
  protected readonly pending = computed(
    () => this.data()?.changes.filter((c) => c.status === 'pending') ?? [],
  );
  protected readonly decided = computed(
    () => this.data()?.changes.filter((c) => c.status !== 'pending') ?? [],
  );
  protected readonly switched = computed(
    () => this.data()?.sites.filter((s) => s.state === 'triagehub').length ?? 0,
  );

  /** The site whose change form is open. */
  protected readonly site = signal<SiteSwitch | null>(null);
  protected readonly kind = signal<Change['kind']>('plan');
  protected readonly date = signal('');
  protected readonly reason = signal<Reason | ''>('');
  protected readonly note = signal('');
  protected readonly reasons = computed(() =>
    REASONS.filter((r) => this.kind() === 'actual' || r.code !== 'as_planned'),
  );
  protected readonly minDate = computed(() =>
    this.kind() === 'plan' ? addDays(this.data()!.today, 1) : null,
  );
  protected readonly maxDate = computed(() =>
    this.kind() === 'actual' ? this.data()!.today : null,
  );
  /** What still stops the request, in words; null when it can go. */
  protected readonly missing = computed(() => {
    const [date, min, max] = [this.date(), this.minDate(), this.maxDate()];
    if (!date) return 'Choose the date.';
    if (min && date < min) return 'A new planned date is after today.';
    if (max && date > max) return 'A switch that happened is dated today or earlier.';
    if (!this.reason()) return 'Choose the reason.';
    if (this.reason() === 'other' && !this.note().trim()) return 'Write the reason in the note.';
    return null;
  });

  constructor() {
    void this.load();
  }

  protected async load(): Promise<void> {
    this.loadError.set(null);
    try {
      this.data.set(await firstValueFrom(this.#http.get<Control>(`${API_BASE}/trial/control`)));
    } catch (e) {
      this.loadError.set(failure(e));
    }
  }

  protected code(siteId: string): string {
    return this.data()?.sites.find((s) => s.siteId === siteId)?.code ?? '';
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected open(site: SiteSwitch): void {
    this.site.set(site);
    this.message.set(null);
    this.choose(site.state === 'due' || site.state === 'triagehub' ? 'actual' : 'plan');
    this.#focus('#tc-form-title');
  }

  protected choose(kind: Change['kind']): void {
    this.kind.set(kind);
    this.date.set('');
    this.reason.set('');
    this.note.set('');
  }

  protected close(): void {
    const code = this.site()?.code;
    this.site.set(null);
    this.#focus(`[data-change="${code}"]`);
  }

  protected async submit(e: Event): Promise<void> {
    e.preventDefault();
    const site = this.site();
    if (!site || this.missing() || this.busy()) return;
    const body = {
      siteId: site.siteId,
      kind: this.kind(),
      date: this.date(),
      reason: this.reason(),
      note: this.note().trim() || null,
    };
    if (await this.#post('/trial/changes', body)) {
      this.site.set(null);
      this.message.set({
        text: `${site.code}: sent. Nothing changes until a second person approves it.`,
        tone: 'info',
      });
      this.#focus('#tc-message');
    }
  }

  protected async decide(change: Change, decision: 'approve' | 'reject' | 'withdraw') {
    if (this.busy()) return;
    const done = { approve: 'approved', reject: 'rejected', withdraw: 'withdrawn' }[decision];
    if (await this.#post(`/trial/changes/${change.id}/decision`, { decision }))
      this.message.set({ text: `${this.code(change.siteId)}: change ${done}.`, tone: 'info' });
    this.#focus('#tc-message');
  }

  async #post(path: string, body: unknown): Promise<boolean> {
    this.busy.set(true);
    this.message.set(null);
    try {
      await firstValueFrom(this.#http.post(`${API_BASE}${path}`, body));
      return true;
    } catch (e) {
      this.message.set({ text: failure(e), tone: 'warning' });
      return false;
    } finally {
      // Read again after a refusal too: another person may have decided first.
      await this.load();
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
  if (status === 401 || error?.code === 'csrf') return 'Sign in again to use trial control.';
  return status >= 400 && status < 500 && typeof error?.title === 'string'
    ? `${error.title}.`
    : UNREACHABLE;
}
