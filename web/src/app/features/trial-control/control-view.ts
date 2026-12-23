import type { Schemas } from '../../core/api/api';

export type Control = Schemas['TrialControl'];
export type SiteSwitch = Schemas['SiteSwitch'];
export type Change = Schemas['ScheduleChange'];
export type Reason = Schemas['ScheduleChangeReason'];

export const REASONS: readonly { code: Reason; label: string }[] = [
  { code: 'as_planned', label: 'As planned' },
  { code: 'site_not_ready', label: 'Site not ready' },
  { code: 'training_incomplete', label: 'Staff training not finished' },
  { code: 'staff_shortage', label: 'Not enough staff' },
  { code: 'technical_problem', label: 'Technical problem' },
  { code: 'approval_delay', label: 'Approval came late' },
  { code: 'date_correction', label: 'Wrong date recorded before' },
  { code: 'other', label: 'Other' },
];

export const reasonLabel = (code: Reason): string => REASONS.find((r) => r.code === code)!.label;

const STATE: Record<SiteSwitch['state'], string> = {
  control: 'Control',
  transition: 'Transition',
  due: 'Switch due',
  triagehub: 'TriageHub',
  unplanned: 'No plan',
};
export const stateLabel = (s: SiteSwitch['state']): string => STATE[s];

const DAY = 86_400_000;
const utc = (day: string): number => Date.parse(`${day}T00:00:00Z`);
const FORMAT = new Intl.DateTimeFormat('en-GB', {
  day: 'numeric',
  month: 'short',
  year: 'numeric',
  timeZone: 'UTC',
});

/** "28 Dec 2026"; an ISO day has no time zone, so none can move it. */
export const dayText = (day: string | null): string =>
  day ? FORMAT.format(utc(day)).replace('Sept', 'Sep') : '–';

export const addDays = (day: string, n: number): string =>
  new Date(utc(day) + n * DAY).toISOString().slice(0, 10);

const daysText = (n: number): string => `${n} ${n === 1 ? 'day' : 'days'}`;

/** How the site stands against the locked plan, in words. */
export function driftText(s: SiteSwitch, today: string): string {
  const n = s.daysFromPlan;
  if (n === null) return '';
  if (s.state === 'due') {
    const late = (utc(today) - utc(s.planNow!)) / DAY;
    return late > 0
      ? `${daysText(late)} past the planned day, not recorded`
      : 'Planned for today, not recorded';
  }
  if (n === 0) return 'On the locked plan';
  return `${daysText(Math.abs(n))} ${n > 0 ? 'after' : 'before'} the locked plan`;
}

export interface Timeline {
  months: { label: string; at: number }[];
  today: number;
  rows: Map<string, { locked: number; now: number; actual: number | null; moved: boolean }>;
}

/** Every date as a share (0 to 100) of one span, so the sites line up under each other as the wedge's staircase. */
export function timeline(c: Control): Timeline {
  const days = c.sites
    .flatMap((s) => [s.lockedPlan, s.planNow, s.switchedOn])
    .filter((d): d is string => d !== null)
    .concat(c.today);
  const first = days.reduce((a, b) => (a < b ? a : b));
  const last = days.reduce((a, b) => (a > b ? a : b));
  const start = utc(`${first.slice(0, 7)}-01`);
  const end = utc(addDays(last, 21));
  const at = (day: string): number => ((utc(day) - start) / (end - start)) * 100;
  const months: Timeline['months'] = [];
  for (const d = new Date(start); d.getTime() < end; d.setUTCMonth(d.getUTCMonth() + 1))
    months.push({
      label: d.toLocaleDateString('en-GB', { month: 'short', timeZone: 'UTC' }).slice(0, 3),
      at: at(d.toISOString().slice(0, 10)),
    });
  return {
    months,
    today: at(c.today),
    rows: new Map(
      c.sites
        .filter((s) => s.lockedPlan && s.planNow)
        .map((s) => [
          s.siteId,
          {
            locked: at(s.lockedPlan!),
            now: at(s.planNow!),
            actual: s.switchedOn ? at(s.switchedOn) : null,
            moved: s.planNow !== s.lockedPlan,
          },
        ]),
    ),
  };
}

/** What one change asks for, as a sentence. */
export function changeText(c: Change): string {
  const to = dayText(c.toDate);
  if (c.kind === 'plan') return `Move the planned switch from ${dayText(c.fromDate)} to ${to}`;
  return c.fromDate
    ? `Correct the actual switch from ${dayText(c.fromDate)} to ${to}`
    : `Record the actual switch on ${to}`;
}
