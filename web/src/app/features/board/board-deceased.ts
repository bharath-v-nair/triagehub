import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { RouterLink } from '@angular/router';
import { Icon } from '../../ui/icon';
import { type BoardRow, deceasedLine } from './board';
import { duration } from './duration';
import { MlcBadge } from './mlc-badge';

/**
 * "Deceased · body in the ED" (ADR 0027 §8): a recorded death, out of the zones and Not triaged, in its own quiet group at the
 * bottom of the board until Left ED. No timer and no alerts; who reported it and the death register reminder (§6).
 */
@Component({
  selector: 'th-board-deceased',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [RouterLink, Icon, MlcBadge],
  templateUrl: './board-deceased.html',
  styleUrl: './board-deceased.css',
})
export class BoardDeceased {
  readonly rows = input.required<BoardRow[]>();
  readonly now = input.required<number>();
  protected readonly line = deceasedLine;

  /** "Died in ED · 25 min ago": the decision's words and how long since it was recorded. */
  protected text(r: BoardRow): string {
    const at = Date.parse(r.decision?.at ?? '');
    const word = r.decision?.word ?? 'Death recorded';
    return Number.isNaN(at)
      ? word
      : `${word} · ${duration(Math.max(0, Math.floor((this.now() - at) / 60_000)))} ago`;
  }
}
