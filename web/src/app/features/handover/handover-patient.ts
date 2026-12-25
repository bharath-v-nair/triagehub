import { ChangeDetectionStrategy, Component, computed, input, output, signal } from '@angular/core';
import { Icon } from '../../ui/icon';
import { ZoneChip } from '../../ui/zone-chip';
import { keepFocus } from '../research/focus';
import {
  EMPTY,
  type Entry,
  type Fact,
  type Line,
  PARTS,
  type Patient,
  entryProblem,
  missingText,
  newItems,
  pieces,
  shortTime,
  toDoText,
} from './handover-view';

/** One patient of the sheet: the records on one side, what goes to the next nurse on the other. */
@Component({
  selector: 'th-handover-patient',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon, ZoneChip],
  templateUrl: './handover-patient.html',
  styleUrl: './handover-patient.css',
})
export class HandoverPatient {
  readonly #focus = keepFocus();
  readonly patient = input.required<Patient>();
  readonly entry = input<Entry>(EMPTY);
  /** An approved sheet: nothing can be changed. */
  readonly stored = input(false);
  /** A record changed after the person first saw this patient. */
  readonly changed = input(false);
  /**
   * A change, for the parent to apply to its newest entry. Never the whole entry: the input here is old until the screen is drawn
   * again, so a tick followed at once by a word would be overwritten.
   */
  readonly entryChange = output<(entry: Entry) => Entry>();

  protected readonly shortTime = shortTime;
  protected readonly toDoText = toDoText;
  protected readonly editing = signal<string | null>(null);

  protected readonly parts = computed(() =>
    PARTS.map((p) => ({
      ...p,
      facts: this.patient()
        .facts.filter((f) => f.part === p.id)
        .map((f) => ({ ...f, pieces: pieces(f, this.entry().lines) })),
    })).filter((p) => p.facts.length),
  );
  protected readonly missing = computed(() => missingText(this.patient().missing));
  protected readonly items = computed(() => newItems(this.entry()));
  protected readonly problem = computed(() => entryProblem(this.entry()));
  protected readonly nothing = computed(
    () => !this.patient().toDo.length && !this.patient().carried.length,
  );

  protected uid(name: string): string {
    return `${name}-${this.patient().arrivalId}`;
  }

  protected sourceOf(line: Line): string {
    const fact: Fact | undefined = this.patient().facts.find((f) => f.id === line.source);
    return fact ? `${fact.label}${fact.at ? `, ${shortTime(fact.at)}` : ''}` : '';
  }

  protected value(e: Event): string {
    return (e.target as HTMLTextAreaElement).value;
  }

  protected patch(change: Partial<Entry>): void {
    this.entryChange.emit((entry) => ({ ...entry, ...change }));
  }

  protected edit(id: string | null): void {
    const was = this.editing();
    this.editing.set(id);
    this.#focus.to(id ? `[data-edit="${id}"]` : `[data-open="${was}"]`);
  }

  protected close(id: string, done: boolean): void {
    this.entryChange.emit((entry) => {
      const others = entry.closed.filter((c) => c !== id);
      return { ...entry, closed: done ? [...others, id] : others };
    });
  }

  protected line(id: string, change: Partial<Line>): void {
    this.entryChange.emit((entry) => ({
      ...entry,
      lines: entry.lines.map((l) => (l.id === id ? { ...l, ...change } : l)),
    }));
  }
}
