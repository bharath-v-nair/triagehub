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

export const displayGuard: CanMatchFn = () => {
  const session = inject(SessionService).session();
  return session?.deviceKind === 'display' || inject(Router).parseUrl(homeFor(session));
};
