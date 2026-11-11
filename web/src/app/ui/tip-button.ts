import {
  ChangeDetectionStrategy,
  Component,
  DestroyRef,
  ElementRef,
  inject,
  input,
  viewChild,
} from '@angular/core';
import { popoverId, setOpen } from '../features/kit/popover';

const SCROLL = { capture: true, passive: true } as const;

/**
 * A compact control whose words live in a tooltip (app frame feedback, 10 Nov): the top bar's live dot, storage warning
 * and Synthetic tag. The sentence is the button's accessible name, so nothing is hover-only (DESIGN.md
 * §Accessibility); the tooltip shows it on hover, keyboard focus or a tap (tablets have no hover). It is a hint popover in
 * the top layer, so it never closes another open panel such as the board's Key; a tap elsewhere or Escape closes it,
 * and so does a scroll, like the kit's status chip.
 */
@Component({
  selector: 'th-tip-button',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `
    <button
      #btn
      type="button"
      class="bt"
      [class.chip]="variant() === 'chip'"
      [attr.aria-label]="label()"
      [attr.data-testid]="testId() || null"
      [attr.aria-describedby]="tip() ? id : null"
      (mouseenter)="show(true)"
      (mouseleave)="show(false)"
      (focus)="show(true)"
      (blur)="show(false)"
      (click)="show(true)"
      (keydown.escape)="show(false)"
    >
      <ng-content />
    </button>
    <div #pop [id]="id" class="tip" popover="hint" role="tooltip">{{ tip() || label() }}</div>
  `,
  styles: `
    :host {
      display: inline-flex;
    }
    .bt {
      display: inline-flex;
      align-items: center;
      justify-content: center;
      gap: 6px;
      min-width: 32px;
      min-height: 32px;
      padding: 0 4px;
      border: 0;
      border-radius: var(--radius);
      background: transparent;
      color: inherit;
      font: inherit;
      cursor: default;
    }
    /* Tablets: 48 px targets (DESIGN.md §Accessibility). */
    :host-context([data-density='comfortable']) .bt {
      min-width: 48px;
      min-height: 48px;
    }
    /* Quiet metadata in a row (board "Triaged by"): text, not a pill, so it never reads as a status (DESIGN.md: no
       pills except the status chip). Its own 28 px target on every density (WCAG 2.5.8: 24 px), like the status chip;
       positioned, so it sits above a card's full-card link. */
    .bt.chip,
    :host-context([data-density='comfortable']) .bt.chip {
      position: relative;
      min-width: 0;
      min-height: 28px;
      max-width: 100%;
      padding: 0 4px;
      border-radius: 4px;
      color: var(--muted-foreground);
      font-size: var(--density-small);
      font-weight: 400;
      line-height: 1;
      white-space: nowrap;
    }
    @media (hover: hover) and (pointer: fine) {
      .bt.chip:hover {
        background: var(--muted);
        color: var(--foreground);
      }
    }
    .bt:focus-visible {
      outline: 3px solid var(--ring);
      outline-offset: 2px;
    }
    .tip {
      position: fixed;
      inset: auto;
      margin: 0;
      max-width: min(320px, calc(100vw - 16px));
      padding: 8px 12px;
      border: 0;
      border-radius: 6px;
      background: var(--foreground);
      color: var(--background);
      font-size: var(--density-small);
      font-weight: 400;
      line-height: 1.4;
      white-space: normal;
      box-shadow: 0 8px 24px rgb(0 0 0 / 0.18);
      pointer-events: none;
    }
  `,
})
export class TipButton {
  /** The whole sentence: the accessible name, and the tooltip unless `tip` says something longer. */
  readonly label = input.required<string>();
  readonly tip = input('');
  readonly testId = input('');
  /** `plain` (top bar: the content is the look) or `chip` (quiet row metadata with a hover tint). */
  readonly variant = input<'plain' | 'chip'>('plain');
  protected readonly id = popoverId('tip');
  private readonly btn = viewChild.required<ElementRef<HTMLElement>>('btn');
  private readonly tipEl = viewChild.required<ElementRef<HTMLElement>>('pop');

  protected show(open: boolean): void {
    const pop = this.tipEl().nativeElement;
    const anchor = this.btn().nativeElement;
    setOpen(pop, anchor, open);
    if (open && pop.style.left) {
      // Centred under a small trigger (a dot, an icon), not hung from its left edge; kept inside the viewport.
      const a = anchor.getBoundingClientRect();
      const vw = document.documentElement.clientWidth;
      const left = a.left + a.width / 2 - pop.offsetWidth / 2;
      pop.style.left = `${Math.round(Math.min(Math.max(8, left), vw - pop.offsetWidth - 8))}px`;
    }
    if (open) document.addEventListener('scroll', this.#hide, SCROLL);
    else document.removeEventListener('scroll', this.#hide, SCROLL);
  }

  readonly #hide = () => this.show(false);
  constructor() {
    inject(DestroyRef).onDestroy(() => document.removeEventListener('scroll', this.#hide, SCROLL));
  }
}
