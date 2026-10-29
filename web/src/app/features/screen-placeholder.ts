import { ChangeDetectionStrategy, Component, input } from '@angular/core';

/** Stands in for a Phase 1 screen until its build step (1.8, 1.9) replaces the route. */
@Component({
  selector: 'th-screen-placeholder',
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<section class="th-placeholder">
    <h1>{{ title() }}</h1>
    <p>{{ note() }}</p>
  </section>`,
  styles: `
    .th-placeholder {
      padding: 24px;
    }
    h1 {
      font-size: 24px;
      margin: 0 0 8px;
    }
  `,
})
export class ScreenPlaceholder {
  readonly title = input('');
  readonly note = input('');
}
