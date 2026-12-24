import type { Schemas } from '../../core/api/api';

export type Readiness = Schemas['Readiness'];
export type SiteReadiness = Schemas['SiteReadiness'];
export type Fact = Schemas['ReadinessFact'];

export const FACTS: Record<
  Fact['kind'],
  { name: string; one: string; many: string; empty: string }
> = {
  people: {
    name: 'People',
    one: 'role without anybody',
    many: 'roles without anybody',
    empty: 'Nobody registered',
  },
  devices: {
    name: 'Devices',
    one: 'kind of device missing',
    many: 'kinds of device missing',
    empty: 'No device registered',
  },
  training: {
    name: 'Training',
    one: 'person still to train',
    many: 'people still to train',
    empty: 'No nurse or doctor to train yet',
  },
  network: {
    name: 'Network',
    one: 'device without a good check',
    many: 'devices without a good check',
    empty: 'No device to check yet',
  },
};

/** "3 of 5 people trained" is read as progress; what blocks a switch is what is still open, so the line says that. */
export function factSummary(f: Fact): string {
  if (f.ok) return 'Done';
  if (!f.lines.length) return FACTS[f.kind].empty;
  const open = f.lines.filter((l) => !l.ok).length;
  return `${open} ${open === 1 ? FACTS[f.kind].one : FACTS[f.kind].many}`;
}

export function openFacts(s: SiteReadiness): string[] {
  return s.facts.filter((f) => !f.ok).map((f) => FACTS[f.kind].name.toLowerCase());
}

/** Hospitals still to switch, the nearest planned day first; those without a day after them; then the ones that switched. */
export function inOrder(sites: readonly SiteReadiness[]): SiteReadiness[] {
  const key = (s: SiteReadiness) => `${s.switchedOn ? 1 : 0}${s.planNow ?? '9999-12-31'}${s.code}`;
  return [...sites].sort((a, b) => key(a).localeCompare(key(b)));
}

/** The record no longer matches what the facts say now: "ready" was recorded with fewer facts open than today. */
export function outOfDate(s: SiteReadiness): boolean {
  const d = s.decision;
  return !!d?.ready && s.facts.some((f) => !f.ok && !d.openFacts.includes(f.kind));
}

export function dayText(day: string | null): string {
  return day
    ? new Date(`${day}T00:00:00Z`).toLocaleDateString('en-GB', {
        day: 'numeric',
        month: 'short',
        year: 'numeric',
        timeZone: 'UTC',
      })
    : 'no date';
}
