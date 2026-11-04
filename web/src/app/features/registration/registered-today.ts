import type { ArrivalRow } from '../../core/store/live-db';

export type TodayState = 'sent' | 'on_device' | 'no_signs_of_life';
export interface TodayRow {
  arrivalId: string;
  token: string | null;
  label: string;
  /** Sex and age, e.g. "M · 36". */
  summary: string;
  /** IST clock time of arrival. */
  time: string;
  state: TodayState;
}

const IST_DAY = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' });
const IST_TIME = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  hour: '2-digit',
  minute: '2-digit',
  hourCycle: 'h23',
});

/**
 * "Registered today" on the desk: the arrivals this device registered (its own store; no server list, ADR 0018), for the
 * current IST day, newest first. A row with no readable arrival time is left out rather than placed on a guessed day.
 */
export function registeredToday(rows: readonly ArrivalRow[], now: Date): TodayRow[] {
  const today = IST_DAY.format(now);
  return rows
    .map((r) => ({ r, at: new Date(String(r['arrivedAt'] ?? '')) }))
    .filter(({ at }) => !Number.isNaN(at.getTime()) && IST_DAY.format(at) === today)
    .sort((a, b) => b.at.getTime() - a.at.getTime())
    .map(({ r, at }) => {
      const token = typeof r['token'] === 'string' ? r['token'] : null;
      return {
        arrivalId: r.arrivalId,
        token,
        label: String(r['patientLabel'] ?? ''),
        summary: String(r['summary'] ?? ''),
        time: IST_TIME.format(at),
        state:
          r['status'] === 'awaiting_death_confirmation'
            ? 'no_signs_of_life'
            : token
              ? 'sent'
              : 'on_device',
      };
    });
}
