import type { components } from '../src/app/core/api/schema';
import { HOSPITAL } from './hospital-data';

type Schemas = components['schemas'];

const row = (
  n: number,
  kind: Schemas['ReportKind'],
  from: string,
  to: string,
  more: Partial<Schemas['ReportList']['reports'][number]> = {},
): Schemas['ReportList']['reports'][number] => ({
  id: `00000000-0000-7000-8000-00000000000${n}`,
  kind,
  siteCode: kind === 'funder' ? null : 'S01',
  from,
  to,
  revision: 1,
  createdAt: '2026-12-10T00:31:00Z',
  status: 'new',
  forwardedRevision: null,
  ...more,
});

export const MONTH = row(1, 'monthly', '2026-11-01', '2026-11-30', {
  revision: 2,
  forwardedRevision: 1,
});
export const FUNDER = row(5, 'funder', '2026-11-01', '2026-11-30');
export const LIST: Schemas['ReportList'] = {
  more: false,
  reports: [
    row(2, 'daily', '2026-12-09', '2026-12-09'),
    row(3, 'daily', '2026-12-08', '2026-12-08', { status: 'opened' }),
    row(4, 'weekly', '2026-11-30', '2026-12-06', { status: 'forwarded' }),
    MONTH,
  ],
};

export const SITE_CONTENT: Schemas['SiteReport'] = {
  layout: 1,
  siteCode: 'S01',
  siteName: 'Trial site S01 (lead)',
  arrivals: 3120,
  days: Array.from({ length: 30 }, (_, i) => ({
    day: `2026-11-${String(i + 1).padStart(2, '0')}`,
    arrivals: 90 + ((i * 37) % 29),
  })),
  figures: HOSPITAL.figures,
  stayedOver24h: 4,
  retriage: { due: 1840, onTime: 1512 },
  triageTargetMinutes: 10,
};

const place = (n: number, more: Partial<Schemas['FunderReport']['sites'][number]> = {}) => ({
  siteCode: `S0${n}`,
  siteName: `Trial site S0${n}`,
  plannedSwitch: `2026-1${n > 3 ? 2 : 0}-05`,
  planNow: `2026-1${n > 3 ? 2 : 0}-05`,
  switched: n < 3 ? '2026-10-05' : null,
  arrivals: 3000 + n * 41,
  arrivalsToDate: 9000 + n * 97,
  triaged: 2900 + n * 39,
  complete: 2700 + n * 30,
  daysWithArrivals: 30,
  ...more,
});

export const FUNDER_CONTENT: Schemas['FunderReport'] = {
  layout: 1,
  arrivals: 22148,
  arrivalsToDate: 65716,
  days: 30,
  sites: [
    place(1),
    place(2, { switched: '2026-10-12' }),
    place(3),
    place(4),
    place(5, { complete: null }),
    place(6),
    place(7),
  ],
};

export const report = (
  of: Schemas['ReportList']['reports'][number],
  content: Schemas['Report']['content'],
  more: Partial<Schemas['Report']> = {},
): Schemas['Report'] => ({
  ...of,
  sha256: '9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08',
  content,
  revisions: [{ id: of.id, revision: of.revision, createdAt: of.createdAt }],
  events: [],
  ...more,
});
