import type { paths } from '../../core/api/schema';

export type OpsSummary =
  paths['/ops/summary']['get']['responses']['200']['content']['application/json'];
export type OpsAlert = OpsSummary['alerts'][number];
export type OpsDevice =
  paths['/ops/devices']['get']['responses']['200']['content']['application/json'][number];
export type Tone = 'ok' | 'warning' | 'critical';

/** The server raises the N33 alert at this age (ADR 0015 B6); the screen only words it. */
export const ALERT_MINUTES = 10;

const KIND: Record<string, string> = {
  tablet: 'Triage tablet',
  desk: 'Registration desk',
  workstation: 'Doctor workstation',
  display: 'Waiting-room TV',
  laptop: 'Laptop',
};
export const kindLabel = (kind: string): string => KIND[kind] ?? kind;

/** "16 min", "1 h 5 min"; under a minute is "under 1 min". */
export function duration(seconds: number): string {
  if (seconds < 60) return 'under 1 min';
  const minutes = Math.floor(seconds / 60);
  if (minutes < 60) return `${minutes} min`;
  const hours = Math.floor(minutes / 60);
  if (hours < 48) return minutes % 60 ? `${hours} h ${minutes % 60} min` : `${hours} h`;
  return `${Math.floor(hours / 24)} d`;
}

/** Last seen as people say it: "now", "4 min ago", "never". */
export function ago(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined) return 'never';
  return seconds < 60 ? 'now' : `${duration(seconds)} ago`;
}

export const secondsSince = (iso: string | null | undefined, now: number): number | null =>
  iso ? Math.max(0, Math.floor((now - Date.parse(iso)) / 1000)) : null;

/** The unsent cell: empty when clear, so the eye finds the devices that hold work. */
export function unsentText(d: OpsDevice, now: number): string {
  if (d.backlog === null || d.backlog === undefined) return 'not reported';
  if (d.backlog === 0) return '';
  const age = secondsSince(d.oldestUnsentAt, now);
  return `${d.backlog} · ${age === null ? 'age unknown' : `oldest ${duration(age)}`}`;
}

const RANK: Record<string, number> = { alert: 0, unsent: 1, storage: 2, ok: 3 };

/** The status shown for a device: the server's, plus "storage" for a reporting device whose browser may evict its queue (H7). */
export function displayStatus(d: OpsDevice): string {
  return d.status === 'ok' && d.storagePersisted === false ? 'storage' : d.status;
}

/** Devices that ever connected, needing action first; never-connected ones (seeded, unused) apart. Unknown status counts as action. */
export function deviceGroups(devices: readonly OpsDevice[]): {
  active: OpsDevice[];
  neverSeen: OpsDevice[];
} {
  const rank = (d: OpsDevice) => RANK[displayStatus(d)] ?? -1;
  return {
    active: devices.filter((d) => d.status !== 'never_seen').sort((a, b) => rank(a) - rank(b)),
    neverSeen: devices.filter((d) => d.status === 'never_seen'),
  };
}

/** An N33 alert as a call to action, action first: who to call, what it holds, what to do. Device and counts only. */
export function alertText(a: OpsAlert): { title: string; body: string } {
  const age = duration(a.oldestUnsentSeconds ?? 0);
  const holds = `${a.backlog} ${a.backlog === 1 ? 'record' : 'records'} not yet on the server for ${age}`;
  const quiet = a.notSeenSeconds ?? Infinity;
  return quiet >= 120
    ? {
        title: `Call the ${a.siteCode} ED in-charge: ${kindLabel(a.deviceKind).toLowerCase()} holding ${holds}`,
        body: `Find ${a.label} and bring it back into Wi-Fi range; it sends by itself. Last seen ${ago(a.notSeenSeconds)}.`,
      }
    : {
        title: `${a.label} is online but holding ${holds}`,
        body: 'The server has not accepted them: check the device for "Sign in again", then tell the site admin.',
      };
}

/** The line at the top of the screen: the most urgent thing first, or a calm "All clear". */
export function headline(s: OpsSummary): { tone: Tone; title: string; detail: string } {
  if (s.health.database === 'down')
    return {
      tone: 'critical',
      title: 'Database not answering',
      detail: 'Clinical screens work offline; saved work waits on devices',
    };
  if (s.alerts.length > 0)
    return {
      tone: 'critical',
      title:
        s.alerts.length === 1 ? '1 device needs action' : `${s.alerts.length} devices need action`,
      detail: `Not on the server for ${ALERT_MINUTES} min or more`,
    };
  if (s.health.auditLog.status === 'broken')
    return {
      tone: 'critical',
      title: 'The audit log was changed',
      detail: 'Stop changes to the database and call the system owner; the runbook has the steps',
    };
  if (s.health.liveUpdates.status === 'stopped')
    return {
      tone: 'critical',
      title: 'Live updates stopped',
      detail: 'Boards and displays are not updating; refresh still works',
    };
  if (s.health.liveUpdates.status === 'lagging')
    return {
      tone: 'warning',
      title: 'Live updates behind',
      detail: `Oldest event waiting ${duration(s.health.liveUpdates.oldestPendingSeconds ?? 0)}`,
    };
  // Fail safe: a status the server cannot give is never shown as fine.
  if (s.health.liveUpdates.status !== 'ok')
    return {
      tone: 'warning',
      title: 'Live updates not reporting',
      detail: 'Boards may be slow to change; check the API health page',
    };
  if (s.health.auditLog.status !== 'ok')
    return {
      tone: 'warning',
      title: 'Audit log not checked',
      detail:
        'The nightly check has not run in the last day; nobody has shown that the log is complete',
    };
  if (s.unsentCommands > 0)
    return {
      tone: 'ok',
      title: 'All clear',
      detail: `${s.unsentCommands} ${s.unsentCommands === 1 ? 'record' : 'records'} not yet on the server, on ${s.devicesWithUnsent} ${s.devicesWithUnsent === 1 ? 'device' : 'devices'}; oldest ${duration(s.oldestUnsyncedSeconds ?? 0)} · alerts at ${ALERT_MINUTES} min`,
    };
  return { tone: 'ok', title: 'All clear', detail: 'Every device has sent everything' };
}

/** 1, 2, 5 × 10ⁿ at or above the value; 10 at least, so an idle hour does not draw a flat line at the top. */
export function niceMax(value: number): number {
  if (value <= 10) return 10;
  const power = 10 ** Math.floor(Math.log10(value));
  for (const step of [1, 2, 2.5, 4, 5, 6, 8, 10]) if (step * power >= value) return step * power;
  return 10 * power;
}

export function barGeometry(values: readonly number[], width: number, height: number, max: number) {
  const slot = width / Math.max(1, values.length);
  return values.map((v, i) => {
    const h = max > 0 ? Math.round((Math.min(v, max) / max) * height) : 0;
    return { x: i * slot + slot * 0.15, width: slot * 0.7, y: height - h, height: h };
  });
}

/** An SVG path through the points; a null (no requests that minute) breaks the line rather than drawing a zero. */
export function linePath(
  values: readonly (number | null | undefined)[],
  width: number,
  height: number,
  max: number,
): string {
  const step = width / Math.max(1, values.length - 1);
  let pen = false;
  const parts: string[] = [];
  values.forEach((v, i) => {
    if (v === null || v === undefined) {
      pen = false;
      return;
    }
    const y = Math.round(height - (Math.min(v, max) / max) * height);
    parts.push(`${pen ? 'L' : 'M'}${Math.round(i * step)},${y}`);
    pen = true;
  });
  return parts.join(' ');
}
