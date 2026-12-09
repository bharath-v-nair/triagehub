/**
 * One formatter for every wait and lateness on the TV, the board and the patient view (ADR 0024 §2): under 120 min
 * "N min", 2 h to under 24 h "2 h 05", 24 h or more whole days "N d". A wall of "37899 min" cannot be read across a room.
 * Fail safe: a negative or broken number reads "0 min", never "NaN".
 */
export function durationParts(min: number): { n: string; unit: string } {
  const m = Number.isFinite(min) ? Math.max(0, Math.floor(min)) : 0;
  if (m < 120) return { n: String(m), unit: 'min' };
  if (m < 24 * 60)
    return { n: `${Math.floor(m / 60)} h ${String(m % 60).padStart(2, '0')}`, unit: '' };
  return { n: String(Math.floor(m / (24 * 60))), unit: 'd' };
}

export function duration(min: number): string {
  const { n, unit } = durationParts(min);
  return unit ? `${n} ${unit}` : n;
}

const IST_DAY = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' });
const IST_DATE = new Intl.DateTimeFormat('en-GB', {
  timeZone: 'Asia/Kolkata',
  day: 'numeric',
  month: 'short',
});

/**
 * Tokens restart every IST day (ADR 0024 §4): a token from an earlier day carries its date ("13 Nov"), so two patients with
 * token 101 never look like one. Null for today's tokens and for an unknown arrival time.
 */
export function tokenDay(arrivedAt: string, now: number): string | null {
  const t = Date.parse(arrivedAt);
  if (Number.isNaN(t)) return null;
  return IST_DAY.format(t) === IST_DAY.format(now) ? null : IST_DATE.format(t);
}
