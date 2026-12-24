import type { components } from '../src/app/core/api/schema';

type Hospital = components['schemas']['HospitalToday'];

const TYPICAL = [
  1.8, 1.4, 1.2, 1, 1.1, 1.6, 2.6, 4.2, 6.1, 7.4, 7.9, 7.2, 6.4, 5.8, 5.2, 5, 5.3, 5.9, 6.6, 6.8,
  5.9, 4.7, 3.4, 2.5,
];
const COUNTS = [2, 1, 0, 1, 2, 1, 3, 5, 8, 9, 11, 8, 7, 9, 3];

/** A busy afternoon: one Red over target, five others late, more arrivals than usual. 14:20 IST. */
export const HOSPITAL: Hospital = {
  asOf: '2026-12-10T08:50:00Z',
  today: '2026-12-10',
  siteCode: 'S01',
  siteName: 'Trial site S01 (lead)',
  targets: { triageMinutes: 10, red: 10, yellow: 30, green: 120, provisional: true },
  now: {
    open: 31,
    zones: [
      {
        zone: 'none',
        here: 4,
        waiting: 4,
        overTarget: 1,
        longestWaitMinutes: 14,
        targetMinutes: 10,
      },
      {
        zone: 'red',
        here: 5,
        waiting: 1,
        overTarget: 1,
        longestWaitMinutes: 16,
        targetMinutes: 10,
      },
      {
        zone: 'yellow',
        here: 12,
        waiting: 6,
        overTarget: 3,
        longestWaitMinutes: 52,
        targetMinutes: 30,
      },
      {
        zone: 'green',
        here: 10,
        waiting: 7,
        overTarget: 1,
        longestWaitMinutes: 141,
        targetMinutes: 120,
      },
    ],
    red: { over: 1, overByRulesOnly: 0, longestWaitMinutes: 16 },
    retriageOverdue: 2,
    waitingForBed: 5,
    longestBedWaitMinutes: 385,
    awaitingDeathConfirmation: 0,
    deceased: 0,
    openOver24h: 1,
  },
  figures: {
    arrivals: 70,
    triaged: 66,
    broughtDead: 1,
    lwbs: 3,
    triage: { within: 49, over: 17, waiting: 3, medianMinutes: 7 },
    zones: [
      {
        zone: 'red',
        arrivals: 9,
        targetMinutes: 10,
        doctor: { within: 6, over: 3, waiting: 0, medianMinutes: 8 },
      },
      {
        zone: 'yellow',
        arrivals: 25,
        targetMinutes: 30,
        doctor: { within: 15, over: 7, waiting: 3, medianMinutes: 24 },
      },
      {
        zone: 'green',
        arrivals: 32,
        targetMinutes: 120,
        doctor: { within: 21, over: 5, waiting: 6, medianMinutes: 71 },
      },
    ],
    dispositions: {
      admitted_ward: 11,
      admitted_icu: 3,
      discharged: 19,
      referred_higher_centre: 2,
      sent_to_op_fast_track: 6,
      lama_dama: 1,
      absconded: 1,
      brought_dead: 1,
    },
  },
  arrivals: {
    soFar: 70,
    typicalSoFar: 51.4,
    typicalPerDay: 107,
    typicalDays: 28,
    hours: TYPICAL.map((typical, hour) => ({ hour, count: COUNTS[hour] ?? null, typical })),
  },
};
