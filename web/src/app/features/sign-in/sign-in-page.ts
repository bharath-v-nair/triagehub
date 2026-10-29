import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { Router } from '@angular/router';
import type { Session } from '../../core/api/api';
import { homeFor } from '../../core/session/roles';
import { SignInForm } from './sign-in-form';

/** S1 route: sign in, then go to the role's home screen. */
@Component({
  selector: 'th-sign-in-page',
  imports: [SignInForm],
  changeDetection: ChangeDetectionStrategy.OnPush,
  template: `<div class="page"><th-sign-in-form (signedIn)="go($event)" /></div>`,
  styles: `
    .page {
      display: grid;
      justify-items: center;
      padding: 32px 16px;
    }
  `,
})
export class SignInPage {
  readonly #router = inject(Router);

  protected go(session: Session): void {
    void this.#router.navigateByUrl(homeFor(session));
  }
}
