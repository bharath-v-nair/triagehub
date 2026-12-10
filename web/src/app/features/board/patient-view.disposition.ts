import {
  ChangeDetectionStrategy,
  Component,
  type ElementRef,
  effect,
  inject,
  input,
  output,
  signal,
  viewChild,
  viewChildren,
} from '@angular/core';
import { Icon } from '../../ui/icon';
import { PinPad } from '../../ui/pin-pad';
import { DISPOSITIONS, type DispositionKind } from './doctor-command';
import { dispositionLabel } from './labels';
import { PinStepUp, type PinStepUpResult } from './pin-step-up';

/**
 * The disposition (doctor only, ADR 0022 §3): the living outcomes in an even grid, then death apart, each death outcome
 * behind its own confirm step naming the token and the doctor's own PIN again (ADR 0027 §2). A no-signs-of-life arrival
 * shows the death choice first. Recorded once. A wrong, blocked or unchecked PIN records nothing: the patient stays living.
 */
@Component({
  selector: 'th-patient-disposition',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, PinPad],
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
  readonly #pins = inject(PinStepUp);

  protected readonly living = DISPOSITIONS.filter((d) => !d.death);
  protected readonly deaths = DISPOSITIONS.filter((d) => d.death);
  protected readonly label = dispositionLabel;
  protected readonly chosen = signal<DispositionKind | null>(null);
  protected readonly confirmDeath = signal(false);
  /** The PIN for the step-up: never stored, never queued; cleared after every check. */
  protected readonly pin = signal('');
  protected readonly pinChecking = signal(false);
  /** Why the last death confirm recorded nothing: no PIN typed, or the server's answer. */
  protected readonly pinProblem = signal<'empty' | Exclude<PinStepUpResult, 'ok'> | null>(null);
  /** Emitted once: a second click before the parent reports it closed must not record a second outcome. */
  protected readonly sent = signal(false);
  private readonly deathButtons = viewChildren<ElementRef<HTMLButtonElement>>('death');
  /** The death outcome to give focus back to after "Go back". */
  #returnTo: DispositionKind | null = null;

  constructor() {
    // Focus follows the step: the PIN pad focuses itself when the confirm opens; the death button chosen when the doctor goes back.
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
    this.pin.set('');
    this.pinProblem.set(null);
  }

  protected cancelDeath(): void {
    this.#returnTo = this.chosen();
    this.chosen.set(null);
    this.confirmDeath.set(false);
    this.pin.set('');
    this.pinProblem.set(null);
  }

  protected async submit(): Promise<void> {
    const kind = this.chosen();
    if (!kind || this.busy() || this.sent() || this.closed() || this.pinChecking()) return;
    const death = DISPOSITIONS.find((d) => d.kind === kind)?.death;
    // A death sets Black and stops the timer (ADR 0025 §5): never recorded without its confirm step.
    if (death && !this.confirmDeath()) {
      this.confirmDeath.set(true);
      return;
    }
    if (death) {
      // ...and never without the doctor's PIN again, checked by the server first (ADR 0027 §2).
      const pin = this.pin();
      if (!/^\d{4}$/.test(pin)) return this.pinProblem.set('empty');
      this.pinChecking.set(true);
      const answer = await this.#pins.confirm(pin);
      this.pinChecking.set(false);
      this.pin.set('');
      if (answer !== 'ok') return this.pinProblem.set(answer);
      this.pinProblem.set(null);
    }
    this.sent.set(true);
    this.record.emit(kind);
  }
}
