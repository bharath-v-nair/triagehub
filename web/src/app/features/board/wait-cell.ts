import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { zoneWord } from '../../ui/zone-chip';
import { type BoardRow, waitState } from './board';

type WaitIn = Pick<BoardRow, 'zone' | 'rulesZone' | 'waitingMin' | 'seen' | 'noSignsOfLife'>;

/** Words for a late wait ("critical · 15 min over Red target"); empty while on time. */
export function waitNote(r: WaitIn): string {
  if (r.noSignsOfLife) return 'since arrival';
  const w = waitState(r);
  const against = w.against ? ` ${zoneWord(w.against)}` : '';
  if (w.level === 'critical') return `critical · ${w.over} min over${against} target`;
  if (w.level === 'over') return `${w.over} min over${against} target`;
  if (w.level === 'due' && w.target) return `${w.target - w.min} min to${against} target`;
  return '';
}

/**
 * Wait for a doctor (ADR 0019 §2): minutes, a bar that fills to the zone's target, and words once late. Late states are
 * violet with text, never a zone colour (§4); against the rules' zone when the rules say more urgent (§5). `note=false`
 * leaves the words to the caller (a card puts them on its second line).
 */
@Component({
  selector: 'th-wait',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @let w = wait();
    <div class="wait" [attr.data-s]="w.level">
      @if (w.level === 'seen') {
        <span class="wait-note">Seen</span>
      } @else {
        <span class="wait-n">{{ w.min }}<small>min</small></span>
        @if (bar() && w.target) {
          <span class="wait-bar" aria-hidden="true"><i [style.width.%]="w.ratio * 100"></i></span>
        }
        @if (note() && text()) {
          <span class="wait-note">{{ text() }}</span>
        }
      }
    </div>
  `,
  styles: `
    :host {
      display: block;
      min-width: 0;
    }
    .wait {
      min-width: 0;
    }
    /* Never under 14 px on the board (feedback 10 Nov). */
    .wait-n small {
      font-size: var(--density-small);
    }
    .wait-bar {
      width: 64px;
    }
    .wait[data-s='seen'] .wait-note {
      color: var(--muted-foreground);
    }
  `,
})
export class WaitCell {
  readonly row = input.required<WaitIn>();
  readonly bar = input(true);
  readonly note = input(true);
  protected readonly wait = computed(() => waitState(this.row()));
  protected readonly text = computed(() => waitNote(this.row()));
}
