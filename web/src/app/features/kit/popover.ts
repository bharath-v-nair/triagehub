import {
  ChangeDetectionStrategy,
  Component,
  ElementRef,
  input,
  signal,
  viewChild,
} from '@angular/core';
import { Icon, type IconName } from '../../ui/icon';

let next = 0;
/** A unique id for a popover and the control that opens it. */
export const popoverId = (prefix: string) => `${prefix}-${++next}`;

/**
 * Places a top-layer popover under its anchor (above when there is no room below), kept inside the viewport. The top
 * layer is never clipped by a scrolling table, so no cell or column has to make room for it.
 */
export function place(anchor: HTMLElement, pop: HTMLElement, gap = 6): void {
  const a = anchor.getBoundingClientRect();
  const w = pop.offsetWidth;
  const h = pop.offsetHeight;
  const vw = document.documentElement.clientWidth;
  const vh = document.documentElement.clientHeight;
  const below = a.bottom + gap + h <= vh || a.top - gap - h < 0;
  pop.style.top = `${Math.round(below ? a.bottom + gap : a.top - gap - h)}px`;
  pop.style.left = `${Math.round(Math.min(Math.max(8, a.left), Math.max(8, vw - w - 8)))}px`;
}

/** Shows or hides a popover element; jsdom and old browsers without the Popover API just skip it. */
export function setOpen(pop: HTMLElement, anchor: HTMLElement, open: boolean): void {
  const p = pop as HTMLElement & { showPopover?: () => void; hidePopover?: () => void };
  if (!p.showPopover) return;
  const isOpen = pop.matches(':popover-open');
  if (open && !isOpen) {
    p.showPopover();
    place(anchor, pop);
  } else if (!open && isOpen) p.hidePopover?.();
}

/**
 * A button that opens a panel of content beside it (the board's ⓘ Key). The panel is a native `popover="auto"`: it
 * closes on Escape and on a click outside, and focus returns to the button.
 */
@Component({
  selector: 'th-popover-button',
  changeDetection: ChangeDetectionStrategy.OnPush,
  imports: [Icon],
  template: `
    <button
      #btn
      type="button"
      class="btn btn-outline pb"
      [attr.aria-expanded]="open()"
      [attr.popovertarget]="id"
    >
      <svg [thIcon]="icon()"></svg>{{ label() }}
    </button>
    <div
      #pop
      [id]="id"
      class="pop"
      popover="auto"
      role="dialog"
      [attr.aria-label]="panelLabel() || label()"
      (toggle)="onToggle($event)"
    >
      <ng-content />
    </div>
  `,
  styles: `
    :host {
      display: inline-flex;
    }
    .pb svg {
      width: 1.1em;
      height: 1.1em;
    }
    .pop {
      position: fixed;
      inset: auto;
      margin: 0;
      max-width: min(520px, calc(100vw - 16px));
      padding: 16px 18px;
      border: 1px solid var(--border);
      border-radius: 8px;
      background: var(--popover, var(--card));
      color: var(--foreground);
      font-size: var(--density-body);
      box-shadow: 0 12px 32px rgb(0 0 0 / 0.16);
      opacity: 0;
      transform: translateY(-4px);
      transition:
        opacity 160ms cubic-bezier(0.2, 0, 0, 1),
        transform 160ms cubic-bezier(0.2, 0, 0, 1),
        display 160ms allow-discrete,
        overlay 160ms allow-discrete;
    }
    .pop:popover-open {
      opacity: 1;
      transform: none;
    }
    @starting-style {
      .pop:popover-open {
        opacity: 0;
        transform: translateY(-4px);
      }
    }
    @media (prefers-reduced-motion: reduce) {
      .pop {
        transition: none;
      }
    }
  `,
})
export class PopoverButton {
  readonly label = input.required<string>();
  readonly icon = input<IconName>('info');
  /** The panel's accessible name, when it should differ from the button's (not `title`: that is also a native tooltip). */
  readonly panelLabel = input('');
  protected readonly id = popoverId('pop');
  protected readonly open = signal(false);
  private readonly btn = viewChild.required<ElementRef<HTMLButtonElement>>('btn');
  private readonly pop = viewChild.required<ElementRef<HTMLElement>>('pop');

  /** The button is the popover's native invoker; this only places the panel and mirrors its state. */
  protected onToggle(e: Event): void {
    const open = (e as ToggleEvent).newState === 'open';
    if (open) place(this.btn().nativeElement, this.pop().nativeElement);
    this.open.set(open);
  }
}
