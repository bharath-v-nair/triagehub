import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';
import { Icon } from '../../ui/icon';

export interface StepRange {
  min: number;
  max: number;
  /** Where the first tap on a blank field lands (e.g. GCS 15): shown at once, so the nurse sees what was set. */
  start: number;
}

/**
 * One tap on − or + (`dir` −1 / +1). On a blank field + sets `start` and − does nothing, so a brush of a glove never
 * fills a missing reading; a whole number moves one step inside the range (a
 * typed value outside it comes back to the nearest limit). Anything else is left exactly as typed: a tap never
 * overwrites what it cannot read, and the rules then say the value is not valid.
 */
export function step(value: string, dir: -1 | 1, r: StepRange): string {
  const text = value.trim();
  if (text === '') return dir === 1 ? String(r.start) : value;
  if (!/^-?\d+$/.test(text)) return value;
  return String(Math.min(r.max, Math.max(r.min, Number(text) + dir)));
}

/**
 * A value tile with glove-sized − and + buttons (DESIGN.md: steppers for small whole-number readings such as falls,
 * gravida and parity; GCS is a one-tap scale, so no tap ever lands on a normal 15 by default). The number stays typeable; typing passes through unchanged and is never corrected.
 * Not for vitals entered fresh each time (RR, SpO2, BP): from blank those need tens of taps, so they are typed.
 */
@Component({
  selector: 'th-stepper',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <button
      type="button"
      class="st-b"
      [attr.aria-label]="label() + ', 1 less'"
      [attr.aria-disabled]="atMin() || null"
      (click)="tap(-1)"
    >
      <svg thIcon="minus"></svg>
    </button>
    <span class="st-v">
      <input
        class="v-input"
        inputmode="numeric"
        autocomplete="off"
        enterkeyhint="next"
        [id]="inputId()"
        [attr.aria-label]="label()"
        [attr.aria-invalid]="invalid() || null"
        [placeholder]="placeholder()"
        [value]="value()"
        (input)="typed($event)"
      />
      @if (unit()) {
        <span class="v-unit">{{ unit() }}</span>
      }
    </span>
    <button
      type="button"
      class="st-b"
      [attr.aria-label]="label() + ', 1 more'"
      [attr.aria-disabled]="atMax() || null"
      (click)="tap(1)"
    >
      <svg thIcon="plus"></svg>
    </button>
  `,
  styleUrl: './stepper.css',
})
export class Stepper {
  readonly value = input('');
  /** The field's accessible name, e.g. "GCS (3–15)"; the buttons say "GCS (3–15), 1 more". */
  readonly label = input.required<string>();
  readonly inputId = input<string | null>(null);
  readonly min = input(0);
  readonly max = input(99);
  readonly start = input(0);
  readonly unit = input('');
  readonly placeholder = input('—');
  readonly invalid = input(false);
  readonly valueChange = output<string>();

  readonly #n = computed(() => {
    const t = this.value().trim();
    return /^-?\d+$/.test(t) ? Number(t) : null;
  });
  /** − is off on a blank field too: only + starts one. */
  protected readonly atMin = computed(() => {
    const n = this.#n();
    return this.value().trim() === '' || (n !== null && n <= this.min());
  });
  protected readonly atMax = computed(() => this.#n() !== null && this.#n()! >= this.max());

  /** An off button stays focusable (aria-disabled, never `disabled`), so focus is not lost at a limit; its tap is ignored. */
  protected tap(dir: -1 | 1): void {
    if (dir === -1 ? this.atMin() : this.atMax()) return;
    const next = step(this.value(), dir, { min: this.min(), max: this.max(), start: this.start() });
    if (next !== this.value()) this.valueChange.emit(next);
  }

  protected typed(e: Event): void {
    this.valueChange.emit((e.target as HTMLInputElement).value);
  }
}
