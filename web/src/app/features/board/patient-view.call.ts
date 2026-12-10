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

/** Unanswered calls before the board asks for a hall check (ADR 0026; the server decides, this only words it). */
export const PRESUMED_LEFT_AFTER = 3;

/**
 * Calls and left without being seen (ADR 0026). A nurse or doctor calls the token; each call is counted. After 3 with no
 * answer the panel asks for a hall check: "Still here" puts the count back to 0 (zone and clock were never touched),
 * "Confirm left" (behind a step naming the token) closes the arrival with no disposition. Until then nothing changes.
 */
@Component({
  selector: 'th-patient-call',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    @if (leftAt() !== null || queued()) {
      <p class="pc-done" data-testid="lwbs-done" role="status">
        <svg thIcon="check"></svg>Left without being seen{{
          leftAt() ? ' · confirmed ' + clock(leftAt()) : ''
        }}{{ queued()?.pending ? ' · not sent yet' : '' }}
      </p>
    } @else if (presumedLeft()) {
      @if (confirming()) {
        <div
          class="pc-box pc-confirm"
          role="group"
          aria-labelledby="pc-ct"
          aria-describedby="pc-cb"
          (keydown.escape)="back()"
        >
          <!-- Focus lands on the question, not on the button that can't be undone: confirming stays a deliberate tap. -->
          <p id="pc-ct" #confirm class="pc-t" tabindex="-1">
            Confirm: left without being seen · token {{ token() }}
          </p>
          <p id="pc-cb">
            Only after you have checked the waiting area and outside. It removes the patient from
            every board and can't be changed. If they come back, register them again.
          </p>
          <div class="actions">
            <button
              type="button"
              class="btn btn-primary"
              [disabled]="busy() || sent()"
              (click)="submit()"
            >
              Confirm left
            </button>
            <button type="button" class="btn btn-ghost" (click)="back()">Go back</button>
          </div>
        </div>
      } @else {
        <div class="pc-box" role="group" aria-labelledby="pc-pt" data-testid="presumed-left">
          <p id="pc-pt" class="pc-t">
            <svg thIcon="call"></svg>Presumed left · check the waiting area
          </p>
          <p>
            Called {{ calls() }} times{{ last() }}, no answer. Until you confirm, the patient keeps
            their zone, place and re-triage timer.
          </p>
          @if (canRecord()) {
            <div class="actions">
              <button
                type="button"
                class="btn btn-primary"
                [disabled]="busy()"
                (click)="stillHere.emit()"
              >
                Still here
              </button>
              <button
                #open
                type="button"
                class="btn btn-outline"
                [disabled]="busy() || sent()"
                (click)="confirming.set(true)"
              >
                Confirm left…
              </button>
              <button
                type="button"
                class="btn btn-outline"
                [disabled]="busy()"
                (click)="call.emit()"
              >
                Call again
              </button>
            </div>
          } @else {
            <p class="pc-note">A nurse or doctor checks the waiting area.</p>
          }
        </div>
      }
    } @else {
      <div class="actions">
        @if (canRecord()) {
          <button
            type="button"
            class="btn btn-outline"
            data-testid="call"
            [disabled]="busy()"
            (click)="call.emit()"
          >
            <svg thIcon="call"></svg>Call token {{ token() }}
          </button>
        }
        <span class="pc-note" data-testid="call-count">{{ countText() }}</span>
      </div>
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
    .pc-done,
    .pc-t {
      display: inline-flex;
      align-items: center;
      gap: 8px;
    }
    .pc-note {
      font-size: var(--density-small);
      color: var(--muted-foreground);
    }
    .actions {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px 12px;
    }
    .actions .btn {
      display: inline-flex;
      align-items: center;
      gap: 6px;
    }
    /* Needs a nurse, not a doctor: the "late" chip's edge colour, never the critical fill. */
    .pc-box {
      display: grid;
      gap: 10px;
      padding: 14px 16px;
      border: 1px solid var(--border);
      border-left: 4px solid var(--timer-due-soon-edge);
      border-radius: var(--radius);
      background: var(--accent);
    }
    /* The step that can't be undone is never calmer than the one before it. */
    .pc-confirm {
      border-width: 2px 2px 2px 6px;
      border-color: var(--timer-due-soon-edge);
    }
    .pc-t {
      font-weight: 700;
      font-size: 1.125rem;
    }
    :host :focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: 2px;
    }
  `,
})
export class PatientCall {
  /** Unanswered calls the server has counted (queued calls are `pendingCalls`: the server decides what counts). */
  readonly calls = input(0);
  /** Calls queued on this workstation that the server does not have yet. */
  readonly pendingCalls = input(0);
  readonly lastCalledAt = input<string | null | undefined>(null);
  /** The server's verdict, or 3 calls counted here: the server's rule, never a looser one. */
  readonly presumedLeft = input(false);
  /** Left without being seen confirmed: the server's Left ED time (null while still here). */
  readonly leftAt = input<string | null>(null);
  /** Confirmed on this workstation; `pending` until the server has it. */
  readonly queued = input<{ pending: boolean } | null>(null);
  /** Nurse or doctor (the server enforces the same rule). */
  readonly canRecord = input.required<boolean>();
  readonly token = input('');
  readonly busy = input(false);
  readonly call = output<void>();
  readonly stillHere = output<void>();
  readonly confirmLeft = output<void>();

  protected readonly confirming = signal(false);
  /** Emitted once: a second click before the parent reports it must not confirm twice. */
  protected readonly sent = signal(false);
  private readonly confirmButton = viewChild<ElementRef<HTMLElement>>('confirm');
  private readonly openButton = viewChild<ElementRef<HTMLButtonElement>>('open');
  #returnFocus = false;

  protected readonly countText = computed(() => {
    const n = this.calls();
    const queued = this.pendingCalls();
    const pending = queued > 0 ? ` · ${queued} not sent yet` : '';
    if (n === 0 && queued === 0)
      return `Not called yet. After ${PRESUMED_LEFT_AFTER} calls with no answer, check the waiting area.`;
    if (n === 0) return `Called${pending}. The count shows once the server has it.`;
    return `Called ${n}×${this.last()}, no answer${pending}. ${PRESUMED_LEFT_AFTER - n > 0 ? `${PRESUMED_LEFT_AFTER - n} more before a check of the waiting area.` : ''}`.trim();
  });

  protected readonly last = computed(() => {
    const t = this.clock(this.lastCalledAt());
    return t ? ` (last ${t})` : '';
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
    // Not stored after all (the send failed, or the server refused it): the buttons come back.
    effect(() => {
      const idle = !this.busy() && !this.queued() && this.leftAt() === null;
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
    this.confirmLeft.emit();
  }

  protected clock(iso: string | null | undefined): string {
    const d = iso ? new Date(iso) : null;
    return d && !Number.isNaN(d.getTime())
      ? d.toLocaleTimeString('en-GB', { hour: '2-digit', minute: '2-digit' })
      : '';
  }
}
