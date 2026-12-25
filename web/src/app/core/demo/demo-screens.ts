import type { Session } from '../api/api';

/** One tap on the demo's start screen or bar: which device this browser becomes, who is signed in, and what opens. */
export interface DemoScreen {
  id: string;
  /** The demo bar's short word. */
  label: string;
  what: string;
  device: 'desk' | 'tablet' | 'laptop' | 'wall_board' | 'display';
  /** Null for a TV: it is paired, nobody signs in. */
  role: string | null;
  home: string;
  icon: 'register' | 'activity' | 'stethoscope' | 'chart' | 'database' | 'monitor' | 'call';
}

/** The seven screens HostedDemoEndpoints offers (ADR 0028 §3): no admin, no hospital manager. */
export const DEMO_SCREENS: readonly DemoScreen[] = [
  {
    id: 'desk',
    label: 'Desk',
    what: 'Registers each arrival',
    device: 'desk',
    role: 'DEO',
    home: '/registration',
    icon: 'register',
  },
  {
    id: 'nurse',
    label: 'Nurse',
    what: 'Takes vital signs, gets the urgency',
    device: 'tablet',
    role: 'Nurse',
    home: '/triage',
    icon: 'activity',
  },
  {
    id: 'doctor',
    label: 'Doctor',
    what: 'Sees who is most urgent',
    device: 'laptop',
    role: 'Doctor',
    home: '/board',
    icon: 'stethoscope',
  },
  {
    id: 'coordinator',
    label: 'Coordinator',
    what: 'Compares seven hospitals',
    device: 'laptop',
    role: 'Coordinator',
    home: '/overview',
    icon: 'chart',
  },
  {
    id: 'analyst',
    label: 'Analyst',
    what: 'Checks the study data',
    device: 'laptop',
    role: 'Analyst',
    home: '/overview',
    icon: 'database',
  },
  {
    id: 'wall',
    label: 'Staff TV',
    what: 'Every queue, no names',
    device: 'wall_board',
    role: null,
    home: '/wall',
    icon: 'monitor',
  },
  {
    id: 'tv',
    label: 'Waiting room',
    what: 'Shows who is called now',
    device: 'display',
    role: null,
    home: '/display',
    icon: 'call',
  },
];

/** Which of the screens this session is, or null. */
export function demoScreenOf(session: Session | null): DemoScreen | null {
  if (!session) return null;
  return (
    DEMO_SCREENS.find((s) =>
      s.role
        ? !!session.staffId && (session.roles ?? []).includes(s.role)
        : !session.staffId && session.deviceKind === s.device,
    ) ?? null
  );
}
