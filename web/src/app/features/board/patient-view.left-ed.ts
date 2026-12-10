import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  computed,
  effect,
  input,
  output,
  signal,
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
    } @else {
      <p class="le-since" data-testid="boarding"><svg thIcon="bed"></svg>{{ since() }}</p>
      @if (!canRecord()) {
        <p class="le-note">A nurse or doctor records Left ED.</p>
      } @else if (confirming()) {
        <div class="le-confirm" role="alertdialog" aria-labelledby="le-t" aria-describedby="le-b">
          <p id="le-t" class="le-t">Confirm: token {{ token() }} has left the ED</p>
          <p id="le-b">
            The patient leaves every board. Record it when they have gone, not before. It can't be
            changed afterwards.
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
            <button type="button" class="btn btn-ghost" (click)="confirming.set(false)">
              Go back
            </button>
          </div>
        </div>
      } @else {
        <div class="actions">
          <button
            type="button"
            class="btn btn-outline"
            [disabled]="busy() || sent()"
            (click)="confirming.set(true)"
          >
            Left ED
          </button>
          <span class="le-note">When the patient has gone to the ward, home or elsewhere.</span>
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
    .le-confirm {
      display: grid;
      gap: 10px;
      padding: 14px 16px;
      border: 2px solid var(--ring);
      border-radius: var(--radius);
      background: var(--card);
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

  /** "Discharged 25 min ago · not left yet" / "Admitted · ward 2 h 10 ago · waiting for a bed". */
  protected readonly since = computed(() => {
    const d = this.decision();
    const at = d?.at ? Date.parse(d.at) : NaN;
    const ago = Number.isNaN(at) ? '' : ` ${duration(Math.max(0, (this.now() - at) / MIN))} ago`;
    return d?.admitted
      ? `${d.word ?? 'Admitted'}${ago} · waiting for a bed`
      : `${d?.word ?? 'Decided'}${ago} · not left yet`;
  });

  constructor() {
    effect(() => this.confirmButton()?.nativeElement.focus());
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
