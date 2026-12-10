import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { type BoardRow, mlcBadge } from './board';

/**
 * The MLC badge on a board row (ADR 0027 §5): a bordered tag, never colour alone. "MLC?" possible (dashed), "MLC"
 * confirmed (solid); the full words for screen readers. Nothing when never raised or cleared.
 */
@Component({
  selector: 'th-mlc-badge',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    @if (badge(); as m) {
      <span class="mlc" [attr.data-mlc]="mlc()" [title]="m.full" data-testid="mlc"
        ><span class="sr-only">{{ m.full }}: </span
        ><span aria-hidden="true">{{ m.short }}</span></span
      >
    }
  `,
  styles: `
    .mlc {
      display: inline-block;
      margin-left: 6px;
      padding: 0 6px;
      border: 1.5px dashed var(--foreground);
      border-radius: 4px;
      font-size: var(--density-small);
      font-weight: 700;
      line-height: 1.4;
      white-space: nowrap;
      vertical-align: middle;
    }
    .mlc[data-mlc='confirmed'] {
      border-style: solid;
      background: var(--foreground);
      color: var(--background);
    }
  `,
})
export class MlcBadge {
  readonly mlc = input<BoardRow['mlc']>(null);
  protected readonly badge = computed(() => mlcBadge({ mlc: this.mlc() }));
}
