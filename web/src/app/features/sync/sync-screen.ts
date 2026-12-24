import { DatePipe } from '@angular/common';
import { HttpClient, HttpErrorResponse } from '@angular/common/http';
import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  Injector,
  afterNextRender,
  computed,
  effect,
  inject,
  signal,
} from '@angular/core';
import { firstValueFrom } from 'rxjs';
import { API_BASE } from '../../core/api/api';
import { LiveConnection } from '../../core/live/live-connection';
import type { OutboxEntry } from '../../core/store/live-db';
import { SyncWorker } from '../../core/sync/sync-worker';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import {
  CHOICE,
  type Conflict,
  type ConflictList,
  type Outcome,
  deviceState,
  dispositionName,
  ending,
  needsNote,
  ownNote,
  story,
  workName,
  zoneName,
} from './sync-view';

/**
 * S19 sync (ADR 0037): the conflicts of the hospital that wait for a person, and the work on this device that the server does
 * not have yet. The device part works without a connection.
 */
@Component({
  selector: 'th-sync-screen',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [DatePipe, Icon, ZoneChip],
  templateUrl: './sync-screen.html',
  styleUrl: './sync-screen.css',
})
export class SyncScreen {
  readonly #http = inject(HttpClient);
  readonly #injector = inject(Injector);
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  protected readonly worker = inject(SyncWorker);
  protected readonly live = inject(LiveConnection);

  protected readonly story = story;
  protected readonly ending = ending;
  protected readonly choiceName = CHOICE;
  protected readonly dispositionName = dispositionName;
  protected readonly workName = workName;
  protected readonly zoneName = zoneName;
  protected readonly deviceState = deviceState;
  protected readonly ownNote = ownNote;

  protected readonly data = signal<ConflictList | null>(null);
  protected readonly error = signal<string | null>(null);
  protected readonly device = signal<OutboxEntry[]>([]);
  protected readonly busy = signal(false);
  protected readonly message = signal<{ text: string; tone: 'info' | 'warning' } | null>(null);
  /** The conflict and the choice whose note or patient is being filled in. */
  protected readonly open = signal<{ id: string; outcome: Outcome } | null>(null);
  protected readonly note = signal('');
  protected readonly patient = signal('');

  protected readonly toDecide = computed(
    () => this.data()?.items.filter((c) => !c.resolvedAt) ?? [],
  );
  protected readonly decided = computed(() => this.data()?.items.filter((c) => c.resolvedAt) ?? []);
  protected readonly missing = computed(() => {
    const o = this.open()?.outcome;
    if (o === 'linked' && !this.patient()) return 'Choose the patient.';
    return o && needsNote(o) && !this.note().trim() ? 'Write why, in a few words.' : null;
  });

  constructor() {
    const off = this.live.listen(() => void this.load());
    const timer = setInterval(() => void this.load(), 30_000);
    inject(DestroyRef).onDestroy(() => {
      off();
      clearInterval(timer);
    });
    effect(() => {
      this.worker.unsent();
      this.worker.conflicts();
      this.worker.rejected();
      void this.#loadDevice();
    });
    void this.load();
  }

  async #loadDevice(): Promise<void> {
    this.device.set(await this.worker.unsettled());
  }

  protected async sendAgain(seq: number): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await this.worker.sendAgain(seq);
    } finally {
      this.busy.set(false);
    }
    await this.#loadDevice();
    const refused = this.device().some((e) => e.seq === seq && e.status === 'rejected');
    this.message.set(
      refused
        ? {
            text: 'The server refused it again. It stays on this device; tell the coordinator.',
            tone: 'warning',
          }
        : { text: 'Sent, or waiting for a connection.', tone: 'info' },
    );
    this.#focus('#sy-message');
  }

  protected async load(): Promise<void> {
    try {
      this.data.set(
        await firstValueFrom(this.#http.get<ConflictList>(`${API_BASE}/sync-conflicts`)),
      );
      this.error.set(null);
      // A chosen patient who left the list is not silently linked.
      if (!this.data()!.waiting.some((w) => w.arrivalId === this.patient())) this.patient.set('');
    } catch (e) {
      this.error.set(failure(e, 'The list of the hospital needs a connection.'));
    }
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  /** Written without a connection: worth showing when the server got it. */
  protected late(at: string, receivedAt: string): boolean {
    return Date.parse(receivedAt) - Date.parse(at) > 120_000;
  }

  /** The patients who came at most a day before the triage was sent. */
  protected candidates(c: Conflict) {
    const from = Date.parse(c.createdAt) - 86_400_000;
    return this.data()?.waiting.filter((w) => Date.parse(w.arrivedAt) >= from) ?? [];
  }

  protected choose(c: Conflict, outcome: Outcome): void {
    this.message.set(null);
    if (!needsNote(outcome) && outcome !== 'linked') return void this.#send(c.id, outcome);
    this.note.set('');
    this.patient.set('');
    this.open.set({ id: c.id, outcome });
    this.#focus(`[data-fill="${c.id}"]`);
  }

  protected cancel(): void {
    const id = this.open()?.id;
    this.open.set(null);
    this.#focus(`[data-conflict="${id}"] button`);
  }

  protected save(e: Event): void {
    e.preventDefault();
    const open = this.open();
    if (open && !this.missing()) void this.#send(open.id, open.outcome);
  }

  async #send(id: string, outcome: Outcome): Promise<void> {
    if (this.busy()) return;
    this.busy.set(true);
    try {
      await firstValueFrom(
        this.#http.post(`${API_BASE}/sync-conflicts/${id}/resolve`, {
          outcome,
          note: needsNote(outcome) ? this.note().trim() : null,
          arrivalId: outcome === 'linked' ? this.patient() : null,
        }),
      );
      this.open.set(null);
      this.message.set({ text: 'Saved. It is now under “Decided”.', tone: 'info' });
    } catch (e) {
      this.message.set({
        text: failure(e, 'Not saved: this needs a connection. Try again when it is back.'),
        tone: 'warning',
      });
    } finally {
      this.busy.set(false);
    }
    this.#focus('#sy-message');
    await this.load();
  }

  #focus(selector: string): void {
    afterNextRender(() => this.#host.querySelector<HTMLElement>(selector)?.focus(), {
      injector: this.#injector,
    });
  }
}

/** A refusal carries the server's own sentence. */
function failure(e: unknown, offline: string): string {
  const { status, error } = e instanceof HttpErrorResponse ? e : { status: 0, error: null };
  if (status === 401 || error?.code === 'csrf') return 'Sign in again to see this list.';
  return status >= 400 && status < 500 && typeof error?.title === 'string'
    ? `${error.title}.`
    : offline;
}
