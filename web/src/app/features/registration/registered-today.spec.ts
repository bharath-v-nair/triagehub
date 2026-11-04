import { registeredToday } from './registered-today';

const row = (arrivedAt: string, over: Record<string, unknown> = {}) => ({
  arrivalId: crypto.randomUUID(),
  patientLabel: 'Synthetic P',
  summary: 'M · 36',
  token: '056',
  arrivedAt,
  status: 'waiting',
  ...over,
});

describe('registeredToday (this desk only, ADR 0018 untouched)', () => {
  // 00:30 IST on 6 Nov: the desk's day turned at IST midnight, not UTC midnight.
  const now = new Date('2026-11-05T19:00:00.000Z');

  it('keeps only arrivals of the current IST day, newest first, with the IST time', () => {
    const yesterday = row('2026-11-05T18:00:00.000Z'); // 23:30 IST, 5 Nov
    const first = row('2026-11-05T18:40:00.000Z'); // 00:10 IST, 6 Nov
    const second = row('2026-11-05T18:50:00.000Z'); // 00:20 IST, 6 Nov
    const list = registeredToday([first, yesterday, second], now);
    expect(list.map((r) => r.arrivalId)).toEqual([second.arrivalId, first.arrivalId]);
    expect(list[0]).toMatchObject({ time: '00:20', label: 'Synthetic P', summary: 'M · 36' });
  });

  it('says whether the token was issued or the arrival is still only on this device', () => {
    const sent = row('2026-11-05T18:50:00.000Z');
    const queued = row('2026-11-05T18:55:00.000Z', { token: null });
    const [q, s] = registeredToday([sent, queued], now);
    expect(q).toMatchObject({ token: null, state: 'on_device' });
    expect(s).toMatchObject({ token: '056', state: 'sent' });
  });

  it('marks a no-signs-of-life arrival so the desk sees it went to the doctor', () => {
    const r = row('2026-11-05T18:50:00.000Z', { status: 'awaiting_death_confirmation' });
    expect(registeredToday([r], now)[0].state).toBe('no_signs_of_life');
  });

  it('skips rows it cannot place in time rather than guessing their day', () => {
    expect(registeredToday([row('not a date'), { arrivalId: 'x' }], now)).toEqual([]);
  });
});
