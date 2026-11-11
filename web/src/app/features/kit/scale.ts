import { ChangeDetectionStrategy, Component, computed, input, output } from '@angular/core';

/**
 * A short whole-number scale answered with one tap (DESIGN.md: pain 0–10): every value is a glove-sized radio. A second
 * tap on the chosen value clears it, so a slip is undone without a separate control. A value it does not offer is
 * shown as no answer, never as the nearest one.
 */
@Component({
  selector: 'th-scale',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <div
      class="sc-row"
      role="radiogroup"
      [class.long]="values().length > 11"
      [style.--n]="values().length"
      [style.--half]="half()"
      [attr.aria-label]="label()"
    >
      @for (n of values(); track n; let first = $first) {
        <button
          type="button"
          class="sc-b"
          role="radio"
          [attr.id]="first ? inputId() : null"
          [attr.aria-checked]="value().trim() === n"
          [tabIndex]="n === focusable() ? 0 : -1"
          (click)="pick(n)"
          (keydown)="key($event, n)"
        >
          {{ n }}
        </button>
      }
    </div>
  `,
  styleUrl: './scale.css',
})
export class Scale {
  readonly value = input('');
  readonly label = input.required<string>();
  /** Given to the first option, so "focus the field" lands on the scale. */
  readonly inputId = input<string | null>(null);
  readonly min = input(0);
  readonly max = input(10);
  readonly valueChange = output<string>();

  protected readonly values = computed(() =>
    Array.from({ length: this.max() - this.min() + 1 }, (_, i) => String(this.min() + i)),
  );

  /** When the row does not fit, two even rows (GCS 3–15: 7 + 6), never one lone stretched button. */
  protected readonly half = computed(() => Math.ceil(this.values().length / 2));

  /** One tab stop (radio group pattern): the chosen value, or the first when none is chosen. */
  protected readonly focusable = computed(() => {
    const v = this.value().trim();
    return this.values().includes(v) ? v : this.values()[0];
  });

  /** Arrow keys move to the next or previous value and pick it, as a radio group does. */
  protected key(e: KeyboardEvent, n: string): void {
    const dir = { ArrowRight: 1, ArrowDown: 1, ArrowLeft: -1, ArrowUp: -1 }[e.key];
    if (!dir) return;
    e.preventDefault();
    const all = this.values();
    const next = all[Math.min(all.length - 1, Math.max(0, all.indexOf(n) + dir))];
    if (next === n) return;
    this.valueChange.emit(next);
    const target = (e.currentTarget as HTMLElement).parentElement?.children[all.indexOf(next)];
    (target as HTMLElement | undefined)?.focus();
  }

  protected pick(n: string): void {
    this.valueChange.emit(this.value().trim() === n ? '' : n);
  }
}
