import type { HandoverScreen } from './features/handover/handover-screen';
import { inject } from '@angular/core';
import { type CanMatchFn, Router, type RouterStateSnapshot, type Routes } from '@angular/router';
import { demoOn } from './core/demo/demo-mode';
import { displayGuard, roleGuard } from './core/session/role.guard';
import { ROUTE_ROLES, homeFor } from './core/session/roles';
import { SessionService } from './core/session/session.service';
import { RegistrationScreen } from './features/registration/registration-screen';
import { ScreenPlaceholder } from './features/screen-placeholder';
import { SignInPage } from './features/sign-in/sign-in-page';

const screen = (title: string, note: string) => ({
  component: ScreenPlaceholder,
  data: { title, note },
});

/** A screen with a half-filled form asks before another one replaces it. A lock removes the screen (null) and never waits for an answer; nor does a sign-out. */
const mayLeave = (
  screen: { mayLeave(): boolean } | null,
  _: unknown,
  __: unknown,
  next: RouterStateSnapshot,
): boolean => signedOut(next) || !screen || screen.mayLeave();

const signedOut = (next: RouterStateSnapshot): boolean => /^\/(signin|start)\b/.test(next.url);

/** The hosted demo's start screen; everywhere else the address does not exist (ADR 0052). */
const demoOnly: CanMatchFn = () => demoOn();
/** On the demo a signed-out visitor never meets a sign-in form or a TV's pairing code: the start screen has both ways in. */
const demoStart =
  (needsTv = false): CanMatchFn =>
  () => {
    const router = inject(Router);
    if (!demoOn()) return true;
    const tv = needsTv && inject(SessionService).session();
    return tv ? true : router.parseUrl('/start');
  };

export const routes: Routes = [
  { path: '', pathMatch: 'full', redirectTo: () => homeFor(inject(SessionService).session()) },
  {
    path: 'start',
    title: 'Try TriageHub',
    data: { signIn: true },
    canMatch: [demoOnly],
    loadComponent: () => import('./features/demo/demo-start').then((m) => m.DemoStart),
  },
  {
    path: 'signin',
    title: 'Sign in',
    data: { signIn: true },
    canMatch: [demoStart()],
    component: SignInPage,
  },
  {
    path: 'registration',
    title: 'Registration',
    canMatch: [roleGuard(ROUTE_ROLES.registration)],
    canDeactivate: [mayLeave],
    component: RegistrationScreen,
  },
  {
    path: 'triage',
    title: 'Triage',
    canMatch: [roleGuard(ROUTE_ROLES.triage)],
    canDeactivate: [mayLeave],
    // Lazy: the rule evaluator and the form stay out of the desk's and the doctor's first load.
    loadComponent: () => import('./features/triage/triage-screen').then((m) => m.TriageScreen),
  },
  {
    path: 'board',
    title: 'Zone board',
    canMatch: [roleGuard(ROUTE_ROLES.board)],
    loadComponent: () => import('./features/board/board-screen').then((m) => m.BoardScreen),
  },
  {
    path: 'handover',
    title: 'Shift handover',
    canMatch: [roleGuard(ROUTE_ROLES.handover)],
    canDeactivate: [
      (screen: HandoverScreen, _: unknown, __: unknown, next: RouterStateSnapshot) =>
        signedOut(next) || screen.mayLeave(),
    ],
    loadComponent: () =>
      import('./features/handover/handover-screen').then((m) => m.HandoverScreen),
  },
  {
    path: 'board/:arrivalId',
    title: 'Patient',
    canMatch: [roleGuard(ROUTE_ROLES.board)],
    loadComponent: () => import('./features/board/patient-view').then((m) => m.PatientView),
  },
  {
    path: 'display',
    title: 'Display',
    data: { kiosk: true },
    canMatch: [displayGuard, demoStart(true)],
    loadComponent: () => import('./features/display/display-screen').then((m) => m.DisplayScreen),
  },
  {
    // The staff wall board (ADR 0019 §10): a paired TV, no staff session, so no role guard; the server checks the device.
    path: 'wall',
    title: 'Staff wall board',
    data: { kiosk: true },
    canMatch: [demoStart(true)],
    loadComponent: () =>
      import('./features/wall-board/wall-board-screen').then((m) => m.WallBoardScreen),
  },
  {
    path: 'hospital',
    title: 'Hospital today',
    canMatch: [roleGuard(ROUTE_ROLES.hospital)],
    loadComponent: () =>
      import('./features/hospital/hospital-screen').then((m) => m.HospitalScreen),
  },
  {
    path: 'ops',
    title: 'Live ops',
    canMatch: [roleGuard(ROUTE_ROLES.ops)],
    loadComponent: () => import('./features/ops/ops-screen').then((m) => m.OpsScreen),
  },
  {
    path: 'overview',
    title: 'Seven-site overview',
    canMatch: [roleGuard(ROUTE_ROLES.overview)],
    loadComponent: () =>
      import('./features/overview/overview-screen').then((m) => m.OverviewScreen),
  },
  {
    path: 'trial',
    title: 'Trial control',
    canMatch: [roleGuard(ROUTE_ROLES.trial)],
    loadComponent: () =>
      import('./features/trial-control/control-screen').then((m) => m.ControlScreen),
  },
  {
    path: 'rules',
    title: 'Rules workbench',
    canMatch: [roleGuard(ROUTE_ROLES.rules)],
    loadComponent: () => import('./features/rules/workbench-screen').then((m) => m.WorkbenchScreen),
  },
  {
    path: 'readiness',
    title: 'Site readiness',
    canMatch: [roleGuard(ROUTE_ROLES.readiness)],
    loadComponent: () =>
      import('./features/readiness/readiness-screen').then((m) => m.ReadinessScreen),
  },
  {
    path: 'sync',
    title: 'Sync',
    canMatch: [roleGuard(ROUTE_ROLES.sync)],
    loadComponent: () => import('./features/sync/sync-screen').then((m) => m.SyncScreen),
  },
  {
    path: 'reports',
    title: 'Reports',
    canMatch: [roleGuard(ROUTE_ROLES.reports)],
    loadComponent: () => import('./features/reports/reports-screen').then((m) => m.ReportsScreen),
  },
  {
    path: 'training',
    title: 'Training',
    canMatch: [roleGuard(ROUTE_ROLES.training)],
    loadComponent: () =>
      import('./features/training/training-screen').then((m) => m.TrainingScreen),
  },
  {
    path: 'safety',
    title: 'Safety review',
    canMatch: [roleGuard(ROUTE_ROLES.safety)],
    loadComponent: () => import('./features/safety/safety-screen').then((m) => m.SafetyScreen),
  },
  {
    path: 'timeline/log',
    title: 'Audit log',
    canMatch: [roleGuard(ROUTE_ROLES.auditLog)],
    loadComponent: () => import('./features/timeline/audit-screen').then((m) => m.AuditScreen),
  },
  {
    path: 'timeline',
    title: 'Patient timeline',
    canMatch: [roleGuard(ROUTE_ROLES.timeline)],
    loadComponent: () =>
      import('./features/timeline/timeline-screen').then((m) => m.TimelineScreen),
  },
  {
    path: 'setup',
    title: 'People and devices',
    canMatch: [roleGuard(ROUTE_ROLES.setup)],
    loadComponent: () => import('./features/setup/setup-screen').then((m) => m.SetupScreen),
  },
  {
    // The data assistant (ADR 0032): a question becomes SQL that a person reads and approves before it runs.
    path: 'data',
    title: 'Ask the pilot data',
    canMatch: [roleGuard(ROUTE_ROLES.data)],
    loadComponent: () => import('./features/data-assistant/data-screen').then((m) => m.DataScreen),
  },
  {
    path: 'quality',
    title: 'Data checks',
    canMatch: [roleGuard(ROUTE_ROLES.quality)],
    loadComponent: () => import('./features/research/quality-screen').then((m) => m.QualityScreen),
  },
  {
    path: 'freezes',
    title: 'Data freezes',
    canMatch: [roleGuard(ROUTE_ROLES.freezes)],
    loadComponent: () => import('./features/research/freezes-screen').then((m) => m.FreezesScreen),
  },
  {
    path: 'results',
    title: 'Study results',
    canMatch: [roleGuard(ROUTE_ROLES.results)],
    loadComponent: () => import('./features/research/results-screen').then((m) => m.ResultsScreen),
  },
  {
    path: 'paper',
    title: 'Paper forms',
    canMatch: [roleGuard(ROUTE_ROLES.paper)],
    loadComponent: () => import('./features/paper/paper-screen').then((m) => m.PaperScreen),
  },
  {
    path: 'queries',
    title: 'Data queries',
    canMatch: [roleGuard(ROUTE_ROLES.queries)],
    loadComponent: () =>
      import('./features/research/site-queries-screen').then((m) => m.SiteQueriesScreen),
  },
  {
    // The public page (ADR 0050): totals only, for anyone; full screen, without the staff chrome.
    path: 'public',
    title: 'Study figures',
    data: { kiosk: true },
    loadComponent: () =>
      import('./features/public-figures/public-figures-screen').then((m) => m.PublicFiguresScreen),
  },
  {
    // The UI kit specimen (docs/design/DESIGN.md): no patient data, so no sign-in; full screen like a kiosk.
    path: 'kit',
    title: 'UI kit',
    data: { kiosk: true },
    loadComponent: () => import('./features/kit/kit-specimen').then((m) => m.KitSpecimen),
  },
  {
    path: 'no-access',
    title: 'No access',
    ...screen('No screen for your role', 'Ask the site admin to check your role.'),
  },
  // Straight home: a redirect to '' would not follow that route's own redirect, and the page would stay empty.
  { path: '**', redirectTo: () => homeFor(inject(SessionService).session()) },
];
