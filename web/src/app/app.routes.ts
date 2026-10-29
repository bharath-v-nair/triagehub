import { inject } from '@angular/core';
import type { Routes } from '@angular/router';
import { displayGuard, roleGuard } from './core/session/role.guard';
import { ROUTE_ROLES, homeFor } from './core/session/roles';
import { SessionService } from './core/session/session.service';
import { ScreenPlaceholder } from './features/screen-placeholder';

const screen = (title: string, note: string) => ({
  component: ScreenPlaceholder,
  data: { title, note },
});

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: () => homeFor(inject(SessionService).session()) },
  {
    path: 'signin',
    ...screen('Sign in', 'Shift sign-in and the sample-data tour (S1) arrive in step 1.8.'),
  },
  {
    path: 'registration',
    canMatch: [roleGuard(ROUTE_ROLES.registration)],
    ...screen('Registration', 'S2, step 1.8.'),
  },
  {
    path: 'triage',
    canMatch: [roleGuard(ROUTE_ROLES.triage)],
    ...screen('Triage', 'S3 and S4, step 1.8.'),
  },
  {
    path: 'board',
    canMatch: [roleGuard(ROUTE_ROLES.board)],
    ...screen('Zone board', 'S5, step 1.9.'),
  },
  { path: 'display', canMatch: [displayGuard], ...screen('Waiting-room display', 'S6, step 1.9.') },
  { path: 'ops', canMatch: [roleGuard(ROUTE_ROLES.ops)], ...screen('Live ops', 'S7, step 1.9.') },
  {
    path: 'overview',
    canMatch: [roleGuard(ROUTE_ROLES.overview)],
    ...screen('Seven-site overview', 'S8, step 1.9.'),
  },
  {
    path: 'no-access',
    ...screen('No screen for your role', 'Ask the site admin to check your role.'),
  },
  { path: '**', redirectTo: '' },
];
