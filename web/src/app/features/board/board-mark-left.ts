import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  type ElementRef,
  effect,
  inject,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { liveQuery } from 'dexie';
import { LiveDb } from '../../core/store/live-db';
import { CommandService } from '../../core/sync/command.service';
import { Icon } from '../../ui/icon';
import { type BoardRow, canMarkLeft, tokenText } from './board';

/**
 * "Mark left" on a row of the over-24-h group (ADR 0026 §6): one tap, then a confirm step naming the token, then the same
 * `/lwbs` command as the patient view, queued like any clinical command. A doctor-seen row gets no button (the doctor records it).
 */
@Component({
  selector: 'th-mark-left',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    @if (marked(); as m) {
      <span class="note" #done tabindex="-1" data-testid="marked-left" role="status"
        ><svg thIcon="check"></svg>Marked left{{ m === 'pending' ? ' · not sent yet' : '' }}</span
      >
    } @else if (confirming()) {
      <span
        class="row"
        role="group"
        [attr.aria-label]="'Confirm token ' + token() + ' left'"
        (keydown.escape)="back()"
      >
        <span class="q" #confirm tabindex="-1" id="ml-q-{{ row().arrivalId }}"
          >Has {{ row().token }}{{ row().tokenDay ? ' (' + row().tokenDay + ')' : '' }} left? This
          removes them from every board.</span
        >
        <button
          type="button"
          class="btn btn-primary"
          data-testid="mark-left-confirm"
          [attr.aria-describedby]="'ml-q-' + row().arrivalId"
          (click)="send()"
        >
          Confirm left
        </button>
        <button type="button" class="btn btn-ghost" (click)="back()">Go back</button>
      </span>
    } @else if (allowed()) {
      <button
        #open
        type="button"
        class="btn btn-outline"
        data-testid="mark-left"
        (click)="confirming.set(true)"
      >
        Mark left<span class="sr-only"> · token {{ token() }}</span>
      </button>
    } @else {
      <span class="note">Seen by a doctor · the doctor records it</span>
    }
    @if (error(); as err) {
      <span class="err" role="alert">{{ err }}</span>
    }
  `,
  styles: `
    :host {
      display: grid;
      justify-items: end;
      gap: 4px;
    }
    .row,
    .note {
      display: inline-flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: flex-end;
      gap: 6px 10px;
    }
    .q {
      font-weight: 600;
    }
    .note,
    .err {
      font-size: var(--density-small);
      color: var(--muted-foreground);
    }
    .err {
      color: var(--destructive);
    }
  `,
})
export class BoardMarkLeft {
  readonly row = input.required<BoardRow>();
  readonly #commands = inject(CommandService);
  readonly #db = inject(LiveDb);
  protected readonly confirming = signal(false);
  /** Queued here ('pending') or stored by the server ('synced'); a refusal takes it back and says why. */
  protected readonly marked = signal<'pending' | 'synced' | null>(null);
  protected readonly error = signal<string | null>(null);
  protected token = () => tokenText(this.row());
  protected allowed = () => canMarkLeft(this.row());
  private readonly confirmButton = viewChild<ElementRef<HTMLElement>>('confirm');
  private readonly doneNote = viewChild<ElementRef<HTMLElement>>('done');
  private readonly openButton = viewChild<ElementRef<HTMLButtonElement>>('open');
  #returnFocus = false;
  #sub: { unsubscribe(): void } | undefined;

  constructor() {
    // The question takes focus, not Confirm: a double tap on "Mark left" never confirms too.
    effect(() => this.confirmButton()?.nativeElement.focus());
    // Confirm removes the focused button: the "Marked left" note takes focus instead.
    effect(() => this.doneNote()?.nativeElement.focus());
    effect(() => {
      const open = this.openButton();
      if (open && this.#returnFocus) {
        open.nativeElement.focus();
        this.#returnFocus = false;
      }
    });
    inject(DestroyRef).onDestroy(() => this.#sub?.unsubscribe());
  }

  protected back(): void {
    this.#returnFocus = true;
    this.confirming.set(false);
  }

  protected async send(): Promise<void> {
    if (this.marked()) return;
    const r = this.row();
    this.error.set(null);
    this.marked.set('pending');
    this.confirming.set(false);
    try {
      const entry = await this.#commands.send({
        kind: 'RecordLwbs',
        path: '/arrivals/{arrivalId}/lwbs',
        params: { arrivalId: r.arrivalId },
        body: { performedAt: new Date().toISOString() },
        arrivalId: r.arrivalId,
        clinical: true,
      });
      // Queued is not stored: follow the command until the server answers, and show a refusal (doctor seen, Red...).
      this.#sub?.unsubscribe();
      this.#sub = liveQuery(() => this.#db.outbox.get({ id: entry.id })).subscribe((e) => {
        if (!e) return;
        if (e.status === 'synced') this.marked.set('synced');
        else if (e.status === 'rejected' || e.status === 'conflict') this.#refused(e.problem);
      });
    } catch (e) {
      this.#refused(e instanceof Error ? e.message : undefined);
    }
  }

  #refused(why: string | undefined): void {
    this.marked.set(null);
    this.error.set(`Not marked left: ${why ?? 'try again.'} Open the patient to see why.`);
  }
}
