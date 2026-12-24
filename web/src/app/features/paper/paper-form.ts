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
import { ZoneChip, zoneWord } from '../../ui/zone-chip';
import { keepFocus } from '../research/focus';
import { BANDS, ITEMS } from './form-items';
import {
  CHOICES,
  type Clock,
  type Draft,
  type Field,
  NUMBERS,
  type PaperValues,
  blank,
  daysFor,
  findItems,
  plusText,
  problemOf,
  settled,
  toDraft,
  toValues,
} from './paper-view';

const SHOWN = 6;
/** Where each box stands on the paper, for boxes with nearly the same words. */
const PLACE = new Map(
  BANDS.flatMap((b) =>
    b.groups.flatMap((g) => g.items.map((i) => [i, `${zoneWord(b.zone)}, ${g.title}`] as const)),
  ),
);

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

  readonly #focus = keepFocus();

  readonly start = input<Draft>(blank());
  readonly period = input<{ from: string; to: string } | null>(null);
  /** The fields that may change; null opens them all. */
  readonly open = input<readonly string[] | null>(null);
  /** While settling: the second entry, which the closed fields show and keep. */
  readonly base = input<PaperValues | null>(null);
  readonly busy = input(false);
  readonly action = input('Save form');
  readonly saved = output<PaperValues>();
  readonly cancelled = output<void>();

  protected readonly bands = BANDS;
  protected readonly numbers = NUMBERS;
  protected readonly label = label;
  protected readonly plusText = plusText;
  protected readonly daysFor = daysFor;

  readonly draft = linkedSignal(() => this.start());
  protected readonly typed = linkedSignal(() => (this.start(), ''));
  protected readonly told = signal('');
  protected readonly problem = signal<string | null>(null);
  readonly #found = computed(() => findItems(ITEMS, this.typed()));
  protected readonly found = computed(() => this.#found().slice(0, SHOWN));
  protected readonly more = computed(() => this.#found().length - this.found().length);
  /** The box that Enter ticks: the best one first, another one by the arrow keys. */
  protected readonly at = linkedSignal(() => (this.typed(), 0));
  protected readonly place = PLACE;
  protected readonly ticked = computed(() => ITEMS.filter((i) => this.draft().ticked.has(i)));
  protected readonly leaving = linkedSignal(() => (this.start(), false));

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
    const [base, draft] = [this.base(), this.draft()];
    // A closed time is one moment: it is shown against the date as it is answered now.
    const clocks =
      base && this.locked(field)
        ? toDraft({ ...base, day: draft.day || base.day }).clocks
        : draft.clocks;
    return clocks[field] ?? { time: '', plus: 0 };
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

  protected move(e: Event, by: number): void {
    e.preventDefault();
    const to = this.at() + by;
    if (to < 0 || to >= this.found().length) return;
    this.at.set(to);
    this.told.set(label(this.found()[to]));
  }

  /** Enter goes to the next field, as Tab does: a form is stored for good, so it is sent only by its button or Ctrl+Enter. */
  protected key(e: KeyboardEvent): void {
    if (e.key !== 'Enter' || e.defaultPrevented) return;
    if (e.ctrlKey || e.metaKey) return this.submit(e);
    const from = e.target as HTMLElement;
    if (!from.matches('input, select')) return;
    e.preventDefault();
    const fields = [
      ...this.#host.querySelectorAll<HTMLElement>(
        'input:not(:disabled, [tabindex="-1"]), select:not(:disabled), button:not(:disabled)',
      ),
    ];
    fields[fields.indexOf(from) + 1]?.focus();
  }

  protected stay(): void {
    this.leaving.set(false);
    this.#focus.to('#pf-save');
  }

  protected cancel(): void {
    if (this.draft() === this.start() && !this.typed()) this.cancelled.emit();
    else this.leaving.set(true);
  }

  /** Enter in the search ticks the box found, and the next one can be typed at once. */
  protected tickFound(e: Event): void {
    e.preventDefault();
    const first = this.found()[this.at()];
    if (!first) return;
    if (this.draft().ticked.has(first)) this.told.set(`${label(first)}: already ticked`);
    else this.toggle(first);
    this.typed.set('');
    // At once, not with the next paint: a fast typist's next letter must not join the old word.
    (e.target as HTMLInputElement).value = '';
  }

  protected submit(e: Event): void {
    e.preventDefault();
    if (this.busy()) return;
    const left = this.typed().trim();
    const problem = problemOf(this.draft(), this.period());
    this.problem.set(
      problem?.text ??
        (left
          ? `Find a box still has “${left}”. Press Enter there to tick it, or clear it.`
          : null),
    );
    if (problem || left) {
      const at = problem ? `[data-field="${problem.field}"]` : '#pf-find';
      this.#host.querySelector<HTMLElement>(at)?.focus();
      return;
    }
    const [base, open] = [this.base(), this.open()];
    this.saved.emit(base && open ? settled(base, this.draft(), open) : toValues(this.draft()));
  }
}
