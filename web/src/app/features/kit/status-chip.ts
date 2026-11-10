import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  DestroyRef,
  computed,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { Icon, type IconName } from '../../ui/icon';
import { popoverId, setOpen } from './popover';

const SCROLL = { capture: true, passive: true } as const;

/** How urgent a status is: critical (solid violet), late (violet tint), soon or note (quiet). Never a zone colour. */
export type StatusTone = 'critical' | 'late' | 'soon' | 'note';
export interface StatusItem {
  tone: StatusTone;
  icon: IconName;
  /** On the chip: two or three words ("Re-triage 6 min late"). */
  short: string;
  /** In the tooltip and the accessible description: the whole sentence. */
  full: string;
}

/**
 * One compact status per row (board feedback, 10 Nov): the most urgent item's icon and short words, "+N" when there is
 * more, and every item's full sentence on hover, focus or tap. The sentences are also the button's accessible
 * description, so nothing is hover-only. `pulse` marks a row that needs action now (off under reduced motion).
 * The sentence panel is a light-dismiss popover (a tap elsewhere or Escape closes it, also on touch screens where the
 * button never blurs) and closes on any scroll, so it never drifts away from its chip.
 */
@Component({
  selector: 'th-status-chip',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    @let t = top();
    <button
      #btn
      type="button"
      class="sc"
      data-testid="status-chip"
      [attr.data-tone]="t.tone"
      [class.pulse]="pulse()"
      [attr.aria-describedby]="id"
      (mouseenter)="show(true)"
      (mouseleave)="show(false)"
      (focus)="show(true)"
      (blur)="show(false)"
      (click)="show(true)"
      (keydown.escape)="show(false)"
    >
      <svg [thIcon]="t.icon"></svg><span class="t">{{ t.short }}</span>
      @if (more() > 0) {
        &ngsp;<span class="more">+{{ more() }}</span>
      }
    </button>
    <div #tip [id]="id" class="tip" popover="auto" role="tooltip">
      @for (i of items(); track i.full) {
        <p>{{ i.full }}</p>
      }
    </div>
  `,
  styles: `
    :host {
      display: inline-flex;
      min-width: 0;
      max-width: 100%;
    }
    .sc {
      position: relative;
      display: inline-flex;
      align-items: center;
      gap: 6px;
      min-width: 0;
      max-width: 100%;
      height: 30px;
      padding: 0 12px 0 9px;
      border: 1px solid transparent;
      border-radius: 999px;
      font-size: var(--density-small);
      font-weight: 600;
      line-height: 1;
      white-space: nowrap;
      cursor: default;
    }
    .sc svg {
      flex: none;
      width: 16px;
      height: 16px;
    }
    .t {
      overflow: hidden;
      text-overflow: ellipsis;
    }
    .more {
      flex: none;
      font-family: var(--font-mono);
      font-weight: 600;
      opacity: 0.85;
    }
    .sc[data-tone='critical'] {
      background: var(--timer-critical-fill);
      border-color: var(--timer-critical-edge);
      color: var(--timer-critical-ink);
    }
    .sc[data-tone='late'] {
      background: var(--timer-due-soon-tint);
      border-color: var(--timer-due-soon-edge);
      color: var(--timer-due-soon-fg);
    }
    .sc[data-tone='soon'],
    .sc[data-tone='note'] {
      background: var(--card);
      border-color: var(--border);
      color: var(--muted-foreground);
    }
    .sc:focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: 2px;
    }
    /* Needs action now: a soft ring that breathes outwards (transform and opacity only). */
    .sc.pulse::after {
      content: '';
      position: absolute;
      inset: -1px;
      border-radius: inherit;
      border: 2px solid var(--timer-critical-edge);
      opacity: 0;
      pointer-events: none;
      animation: sc-pulse 2.4s cubic-bezier(0.2, 0, 0, 1) infinite;
    }
    @keyframes sc-pulse {
      0% {
        opacity: 0.55;
        transform: scale(1);
      }
      70%,
      100% {
        opacity: 0;
        transform: scale(1.08, 1.4);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .sc.pulse::after {
        animation: none;
      }
    }
    .tip {
      position: fixed;
      inset: auto;
      margin: 0;
      max-width: min(360px, calc(100vw - 16px));
      padding: 8px 12px;
      border: 0;
      border-radius: 6px;
      background: var(--foreground);
      color: var(--background);
      font-size: var(--density-small);
      line-height: 1.4;
      box-shadow: 0 8px 24px rgb(0 0 0 / 0.18);
      pointer-events: none;
    }
    .tip p {
      margin: 0;
    }
    .tip p + p {
      margin-top: 4px;
    }
  `,
})
export class StatusChip {
  /** Most urgent first; the chip shows the first. Must not be empty. */
  readonly items = input.required<readonly StatusItem[]>();
  readonly pulse = input(false);
  protected readonly id = popoverId('status');
  protected readonly top = computed(() => this.items()[0]!);
  protected readonly more = computed(() => this.items().length - 1);
  private readonly btn = viewChild.required<ElementRef<HTMLElement>>('btn');
  private readonly tip = viewChild.required<ElementRef<HTMLElement>>('tip');

  protected show(open: boolean): void {
    setOpen(this.tip().nativeElement, this.btn().nativeElement, open);
    if (open) document.addEventListener('scroll', this.#hide, SCROLL);
    else document.removeEventListener('scroll', this.#hide, SCROLL);
  }

  readonly #hide = () => this.show(false);
  constructor() {
    inject(DestroyRef).onDestroy(() => document.removeEventListener('scroll', this.#hide, SCROLL));
  }
}
