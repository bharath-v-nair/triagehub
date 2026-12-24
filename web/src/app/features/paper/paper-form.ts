import { NgTemplateOutlet } from '@angular/common';
import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  computed,
  inject,
  input,
  linkedSignal,
  output,
  signal,
} from '@angular/core';
import { label } from '../../core/labels';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { BANDS, ITEMS } from './form-items';
import {
  CHOICES,
  type Clock,
  type Draft,
  type Field,
  NUMBERS,
  type PaperValues,
  blank,
  findItems,
  plusText,
  problemOf,
  toValues,
} from './paper-view';

/**
 * The G.O. form, in the order of the paper, for a person who types with one eye on the pile: every field by keyboard, and a
 * box by the first letters of its words. When differences are settled, only the fields in `open` can change.
 */
@Component({
  selector: 'th-paper-form',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, NgTemplateOutlet, ZoneChip],
  templateUrl: './paper-form.html',
  styleUrl: './paper-form.css',
})
export class PaperForm {
  readonly #host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;

  readonly start = input<Draft>(blank());
  readonly period = input<{ from: string; to: string } | null>(null);
  /** The fields that may change; null opens them all. */
  readonly open = input<readonly string[] | null>(null);
  readonly busy = input(false);
  readonly action = input('Save form');
  readonly saved = output<PaperValues>();
  readonly cancelled = output<void>();

  protected readonly bands = BANDS;
  protected readonly numbers = NUMBERS;
  protected readonly label = label;
  protected readonly plusText = plusText;
  protected readonly days = [0, 1, 2, 3];

  readonly draft = linkedSignal(() => this.start());
  protected readonly typed = signal('');
  protected readonly told = signal('');
  protected readonly problem = signal<string | null>(null);
  protected readonly found = computed(() => findItems(ITEMS, this.typed()).slice(0, 6));

  protected locked(field: string): boolean {
    const open = this.open();
    return !!open && !open.includes(field);
  }

  protected text(field: Field): string {
    return this.draft().text[field] ?? '';
  }

  protected options(field: Field) {
    return CHOICES[field] ?? [];
  }

  protected clockOf(field: Field): Clock {
    return this.draft().clocks[field] ?? { time: '', plus: 0 };
  }

  protected value(e: Event): string {
    return (e.target as HTMLInputElement).value;
  }

  protected patch(change: Partial<Draft>): void {
    this.problem.set(null);
    this.draft.update((d) => ({ ...d, ...change }));
  }

  protected write(field: Field, text: string): void {
    this.patch({ text: { ...this.draft().text, [field]: text } });
  }

  protected clock(field: Field, change: { time?: string; plus?: number }): void {
    this.patch({
      clocks: { ...this.draft().clocks, [field]: { ...this.clockOf(field), ...change } },
    });
  }

  protected toggle(item: string): void {
    const ticked = new Set(this.draft().ticked);
    const on = !ticked.delete(item);
    if (on) ticked.add(item);
    this.patch({ ticked });
    this.told.set(`${label(item)}: ${on ? 'ticked' : 'not ticked'}`);
  }

  /** Enter in the search ticks the first box found, and the next one can be typed at once. It never sends the form. */
  protected tickFound(e: Event): void {
    e.preventDefault();
    const first = this.found()[0];
    if (!first) return;
    this.toggle(first);
    this.typed.set('');
  }

  protected submit(e: Event): void {
    e.preventDefault();
    if (this.busy()) return;
    const problem = problemOf(this.draft());
    this.problem.set(problem);
    if (problem) {
      this.#host
        .querySelector<HTMLElement>(this.draft().day ? '.numbers input' : '#pf-day')
        ?.focus();
      return;
    }
    this.saved.emit(toValues(this.draft()));
  }
}
