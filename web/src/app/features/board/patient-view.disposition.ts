import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  effect,
  input,
  output,
  signal,
  viewChild,
  viewChildren,
} from '@angular/core';
import { Icon } from '../../ui/icon';
import { DISPOSITIONS, type DispositionKind } from './doctor-command';
import { dispositionLabel } from './labels';

/**
 * The disposition (doctor only, ADR 0022 §3): the living outcomes in an even grid, then death apart, each death outcome
 * behind its own confirm step naming the token. A no-signs-of-life arrival shows the death choice first. Recorded once.
 */
@Component({
  selector: 'th-patient-disposition',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  templateUrl: './patient-view.disposition.html',
  styleUrl: './patient-view.disposition.css',
})
export class PatientDisposition {
  /** The server's disposition, if any. */
  readonly recorded = input<string | null | undefined>(null);
  /** One recorded on this workstation; `pending` until the server has it. */
  readonly queued = input<{ kind: string; pending: boolean } | null>(null);
  /** Closed without a disposition shown here (another workstation, or one being queued now). */
  readonly closed = input(false);
  readonly isDoctor = input.required<boolean>();
  readonly noSignsOfLife = input(false);
  readonly token = input('');
  readonly busy = input(false);
  readonly record = output<DispositionKind>();

  protected readonly living = DISPOSITIONS.filter((d) => !d.death);
  protected readonly deaths = DISPOSITIONS.filter((d) => d.death);
  protected readonly label = dispositionLabel;
  protected readonly chosen = signal<DispositionKind | null>(null);
  protected readonly confirmDeath = signal(false);
  /** Emitted once: a second click before the parent reports it closed must not record a second outcome. */
  protected readonly sent = signal(false);
  private readonly confirmButton = viewChild<ElementRef<HTMLButtonElement>>('confirm');
  private readonly deathButtons = viewChildren<ElementRef<HTMLButtonElement>>('death');
  /** The death outcome to give focus back to after "Go back". */
  #returnTo: DispositionKind | null = null;

  constructor() {
    // Focus follows the step: the confirm button when it opens, the death button chosen when the doctor goes back.
    effect(() => this.confirmButton()?.nativeElement.focus());
    effect(() => {
      const buttons = this.deathButtons();
      if (!this.#returnTo) return;
      buttons
        .find((b) => b.nativeElement.dataset['kind'] === this.#returnTo)
        ?.nativeElement.focus();
      this.#returnTo = null;
    });
  }

  protected choose(kind: DispositionKind): void {
    this.chosen.set(kind);
    this.confirmDeath.set(false);
  }

  /** A death outcome goes straight to its own confirmation, apart from the other outcomes. */
  protected chooseDeath(kind: DispositionKind): void {
    this.chosen.set(kind);
    this.confirmDeath.set(true);
  }

  protected cancelDeath(): void {
    this.#returnTo = this.chosen();
    this.chosen.set(null);
    this.confirmDeath.set(false);
  }

  protected submit(): void {
    const kind = this.chosen();
    if (!kind || this.busy() || this.sent() || this.closed()) return;
    // A death sets Black and stops the timer (ADR 0025 §5): never recorded without its confirm step.
    if (DISPOSITIONS.find((d) => d.kind === kind)?.death && !this.confirmDeath()) {
      this.confirmDeath.set(true);
      return;
    }
    this.sent.set(true);
    this.record.emit(kind);
  }
}
