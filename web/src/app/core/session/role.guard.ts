import { inject } from '@angular/core';
import { type CanMatchFn, Router } from '@angular/router';
import { hasAnyRole, homeFor } from './roles';
import { SessionService } from './session.service';

/** Lets a route match only for the session's roles; anyone else goes to their own home screen. */
export function roleGuard(roles: readonly string[]): CanMatchFn {
  return () => {
    const session = inject(SessionService).session();
    return hasAnyRole(session, roles) || inject(Router).parseUrl(homeFor(session));
  };
}

/**
 * The waiting-room display: a paired TV, or a browser nobody is signed in on, which may be a TV that still needs its pairing
 * code (the server decides). A signed-in person and the wall board go to their own screen.
 */
export const displayGuard: CanMatchFn = () => {
  const home = homeFor(inject(SessionService).session());
  return home === '/display' || home === '/signin' || inject(Router).parseUrl(home);
};
