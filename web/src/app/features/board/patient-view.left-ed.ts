import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  computed,
  effect,
  input,
  output,
  signal,
  untracked,
  viewChild,
} from '@angular/core';
import { Icon } from '../../ui/icon';
import type { BoardRow } from './board';
import { duration } from './duration';

const MIN = 60_000;

/**
 * Left ED (ADR 0025): after the doctor's decision, a nurse or doctor records that the patient has physically left the
 * ED. Until then the patient stays on every board; an admitted patient shows the boarding clock ("waiting for a bed").
 * One button behind a confirm step naming the token; recorded once.
 */
@Component({
  selector: 'th-patient-left-ed',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    @if (leftEdAt()) {
      <p class="le-done" data-testid="left-ed">
        <svg thIcon="check"></svg>Left the ED at <strong>{{ clock(leftEdAt()) }}</strong>
      </p>
    } @else if (queued(); as q) {
      <p class="le-done" data-testid="left-ed">
        Left ED recorded here{{ q.pending ? ' · not sent yet' : '' }}
      </p>
    } @else if (closed()) {
      <p class="le-done" data-testid="left-ed">Left the ED</p>
    } @else {
      <p class="le-since" data-testid="boarding">
        <svg [thIcon]="decision()?.admitted ? 'bed' : 'clock'"></svg>{{ since() }}
      </p>
      @if (!canRecord()) {
        <p class="le-note">A nurse or doctor records Left ED.</p>
      } @else if (confirming()) {
        <div
          class="le-confirm"
          role="alertdialog"
          aria-labelledby="le-t"
          aria-describedby="le-b"
          (keydown.escape)="back()"
        >
          <p id="le-t" class="le-t">Confirm: Left ED · token {{ token() }}</p>
          <p id="le-b">
            Record this only after
            {{ death() ? 'the body has been moved' : 'the patient has gone' }}. It removes them from
            every board and can't be changed.
          </p>
          <div class="actions">
            <button
              #confirm
              type="button"
              class="btn btn-primary"
              [disabled]="busy() || sent()"
              (click)="submit()"
            >
              Confirm Left ED
            </button>
            <button type="button" class="btn btn-ghost" (click)="back()">Go back</button>
          </div>
        </div>
      } @else {
        <div class="actions">
          <button
            #open
            type="button"
            class="btn btn-outline"
            [disabled]="busy() || sent()"
            (click)="confirming.set(true)"
          >
            Left ED
          </button>
          <span class="le-note">{{
            death()
              ? 'When the body has been moved.'
              : 'When the patient has gone to the ward, home or elsewhere.'
          }}</span>
        </div>
      }
    }
  `,
  styles: `
    :host {
      display: grid;
      gap: 12px;
    }
    p {
      margin: 0;
    }
    .le-since,
    .le-done {
      display: inline-flex;
      align-items: center;
      gap: 8px;
    }
    .le-note {
      font-size: var(--density-small);
      color: var(--muted-foreground);
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px 12px;
    }
    /* Never the focus colour: the auto-focused Confirm button's ring must be the only "focused" look. */
    .le-confirm {
      display: grid;
      gap: 10px;
      padding: 14px 16px;
      border: 1px solid var(--border);
      border-left: 4px solid var(--primary);
      border-radius: var(--radius);
      background: var(--accent);
    }
    .le-t {
      font-weight: 700;
      font-size: 1.125rem;
    }
    :host :focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: 2px;
    }
  `,
})
export class PatientLeftEd {
  /** The decision as the board has it (word null when this app does not know the kind). */
  readonly decision = input<BoardRow['decision']>(null);
  readonly leftEdAt = input<string | null | undefined>(null);
  /** Left ED recorded on this workstation; `pending` until the server has it. */
  readonly queued = input<{ pending: boolean } | null>(null);
  /** Left on this workstation's say-so without a Left ED row here (absconded, or Left ED being queued now). */
  readonly closed = input(false);
  /** Nurse or doctor (the server enforces the same rule). */
  readonly canRecord = input.required<boolean>();
  readonly token = input('');
  readonly busy = input(false);
  readonly now = input(Date.now());
  readonly record = output<void>();

  protected readonly confirming = signal(false);
  /** Emitted once: a second click before the parent reports it must not record a second exit. */
  protected readonly sent = signal(false);
  private readonly confirmButton = viewChild<ElementRef<HTMLButtonElement>>('confirm');
  private readonly openButton = viewChild<ElementRef<HTMLButtonElement>>('open');
  /** Set by "Go back": focus returns to the Left ED button, never to the page. */
  #returnFocus = false;
  protected readonly death = computed(() => !!this.decision()?.death);

  /** "Discharged, 25 min ago. Not left yet." / "Admitted · ward, 2 h 10 ago. Waiting for a bed." */
  protected readonly since = computed(() => {
    const d = this.decision();
    const at = d?.at ? Date.parse(d.at) : NaN;
    const ago = Number.isNaN(at) ? '' : `, ${duration(Math.max(0, (this.now() - at) / MIN))} ago`;
    if (d?.death) return `${d.word ?? 'Death'}${ago}. Body not moved yet.`;
    return d?.admitted
      ? `${d.word ?? 'Admitted'}${ago}. Waiting for a bed.`
      : `${d?.word ?? 'Decided'}${ago}. Not left yet.`;
  });

  constructor() {
    effect(() => this.confirmButton()?.nativeElement.focus());
    effect(() => {
      const open = this.openButton();
      if (open && this.#returnFocus) {
        open.nativeElement.focus();
        this.#returnFocus = false;
      }
    });
    // Not stored after all (the send failed, or the server refused it): the button comes back so it can be tried again.
    effect(() => {
      const idle = !this.busy() && !this.closed() && !this.queued() && !this.leftEdAt();
      untracked(() => {
        if (idle && this.sent()) {
          this.sent.set(false);
          this.confirming.set(false);
        }
      });
    });
  }

  protected back(): void {
    this.#returnFocus = true;
    this.confirming.set(false);
  }

  protected submit(): void {
    if (this.busy() || this.sent()) return;
    this.sent.set(true);
    this.record.emit();
  }

  protected clock(iso: string | null | undefined): string {
    const d = iso ? new Date(iso) : null;
    return d && !Number.isNaN(d.getTime())
      ? d.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })
      : '';
  }
}
