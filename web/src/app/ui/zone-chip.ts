import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { Icon, type IconName } from './icon';

const ZONES: Record<string, { label: string; icon: IconName }> = {
  red: { label: 'Red', icon: 'triangle' },
  yellow: { label: 'Yellow', icon: 'circle' },
  green: { label: 'Green', icon: 'square' },
  black: { label: 'Black', icon: 'cross' },
};

/** Zone word for a zone id; an unknown or missing zone is "Not triaged", never a zone it is not. */
export const zoneWord = (z: string | null | undefined): string =>
  (z && ZONES[z]?.label) || (z === 'incomplete' ? 'Incomplete' : 'Not triaged');

/**
 * A zone as the kit shows it (ADR 0019 §1): solid chip, shape + word, never colour alone. `text` shows only the shape and
 * the word in the zone's ink (kit `.zone-text`), for lists of findings.
 */
@Component({
  selector: 'th-zone-chip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <span
      [class]="text() ? 'zone-text' : 'zone-badge ' + size()"
      [attr.data-zone]="known() ? zone() : zone() === 'incomplete' ? 'incomplete' : 'none'"
    >
      @if (shape(); as s) {
        <svg [thIcon]="s"></svg>
      }
      {{ label() || word() }}
    </span>
  `,
  styles: ':host { display: inline-flex; }',
})
export class ZoneChip {
  readonly zone = input<string | null | undefined>(null);
  readonly size = input<'' | 'sm' | 'lg' | 'xl'>('');
  readonly text = input(false);
  /** Replaces the zone word, e.g. a finding next to the shape. */
  readonly label = input('');
  protected readonly known = computed(() => !!this.zone() && !!ZONES[this.zone()!]);
  protected readonly shape = computed(() => (this.known() ? ZONES[this.zone()!].icon : null));
  protected readonly word = computed(() => zoneWord(this.zone()));
}
