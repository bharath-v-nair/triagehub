import { ChangeDetectionStrategy, Component, input } from '@angular/core';

export type IconName =
  | 'triangle'
  | 'circle'
  | 'square'
  | 'cross'
  | 'check'
  | 'alert'
  | 'search'
  | 'chevron'
  | 'arrowUp'
  | 'arrowDown'
  | 'sync'
  | 'clock'
  | 'close'
  | 'table'
  | 'columns';

/** Zone shapes and the cross are filled; the rest are line icons. */
const FILLED = new Set<IconName>(['triangle', 'circle', 'square', 'cross']);

/**
 * The kit's inline icons (design/mockups/js/ui.js), decorative only: the words next to them carry the meaning, so the
 * host is `aria-hidden`. Use as `<svg thIcon="alert"></svg>`.
 */
@Component({
  // An attribute on <svg>: an SVG child must itself be an <svg> element, so the selector cannot be a th- element.
  // eslint-disable-next-line @angular-eslint/component-selector
  selector: 'svg[thIcon]',
  changeDetection: ChangeDetectionStrategy.OnPush,
  host: {
    viewBox: '0 0 24 24',
    'aria-hidden': 'true',
    focusable: 'false',
    '[attr.fill]': "filled() ? 'currentColor' : 'none'",
    '[attr.stroke]': "filled() ? null : 'currentColor'",
    '[attr.stroke-width]': 'filled() ? null : 2',
    '[attr.stroke-linecap]': "filled() ? null : 'round'",
    '[attr.stroke-linejoin]': "filled() ? null : 'round'",
  },
  template: `
    @switch (thIcon()) {
      @case ('triangle') {
        <svg:path d="M12 3 22.5 21h-21z" />
      }
      @case ('circle') {
        <svg:circle cx="12" cy="12" r="10" />
      }
      @case ('square') {
        <svg:rect x="2.5" y="2.5" width="19" height="19" rx="1" />
      }
      @case ('cross') {
        <svg:path
          d="M4.5 2 12 9.5 19.5 2 22 4.5 14.5 12 22 19.5 19.5 22 12 14.5 4.5 22 2 19.5 9.5 12 2 4.5z"
        />
      }
      @case ('check') {
        <svg:path d="m4 12.5 5 5L20 6.5" />
      }
      @case ('alert') {
        <svg:path d="M12 3 22 20H2z" />
        <svg:path d="M12 10v4" />
        <svg:circle cx="12" cy="17" r="0.6" fill="currentColor" />
      }
      @case ('search') {
        <svg:circle cx="11" cy="11" r="7" />
        <svg:path d="m20 20-4-4" />
      }
      @case ('chevron') {
        <svg:path d="m9 5 7 7-7 7" />
      }
      @case ('arrowUp') {
        <svg:path d="M12 20V5M6 11l6-6 6 6" />
      }
      @case ('arrowDown') {
        <svg:path d="M12 4v15M6 13l6 6 6-6" />
      }
      @case ('sync') {
        <svg:path d="M4 12a8 8 0 0 1 14-5.3L20 9M20 4v5h-5M20 12a8 8 0 0 1-14 5.3L4 15M4 20v-5h5" />
      }
      @case ('clock') {
        <svg:circle cx="12" cy="12" r="9.5" />
        <svg:path d="M12 7v5l3 2" />
      }
      @case ('close') {
        <svg:path d="M6 6l12 12M18 6 6 18" />
      }
      @case ('table') {
        <svg:rect x="3" y="4" width="18" height="16" rx="1.5" />
        <svg:path d="M3 10h18M3 15h18M9 4v16" />
      }
      @case ('columns') {
        <svg:rect x="3" y="4" width="5" height="16" rx="1" />
        <svg:rect x="9.5" y="4" width="5" height="16" rx="1" />
        <svg:rect x="16" y="4" width="5" height="16" rx="1" />
      }
    }
  `,
})
export class Icon {
  readonly thIcon = input.required<IconName>();
  protected filled(): boolean {
    return FILLED.has(this.thIcon());
  }
}
