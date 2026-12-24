import { type AuditRow, daysProblem, roleName, what } from './audit';

const row = (action: string, entity: string): AuditRow => ({
  id: '1',
  device: null,
  at: '2026-12-08T09:00:00+05:30',
  site: 'S01',
  role: 'Nurse',
  person: null,
  action,
  entity,
  fields: [],
  intact: true,
  visit: null,
});

describe('the audit search', () => {
  it('says what was done in words', () => {
    expect(what(row('session.pin_failed', 'identity.device_session'))).toBe('Wrong PIN');
    expect(what(row('record.view', 'registration.arrival'))).toBe('Visit: opened');
    expect(what(row('update', 'triage.arrival_state'))).toBe('Board: changed');
    // A new action shows its own name, never nothing.
    expect(what(row('new.action', 'new.table'))).toBe('new.table: new.action');
  });

  it('names a role as staff do, and an unknown one as it is', () => {
    expect([roleName('DEO'), roleName('Other'), roleName(null)]).toEqual([
      'Registration desk',
      'Other',
      '',
    ]);
  });

  it('limits the days before it asks', () => {
    expect(daysProblem('2026-12-01', '')).toContain('first and the last');
    expect(daysProblem('2026-12-02', '2026-12-01')).toContain('before the first');
    expect(daysProblem('2026-12-01', '2027-01-01')).toContain('31 days');
    expect(daysProblem('2026-12-01', '2026-12-31')).toBeNull();
    expect(daysProblem('2026-12-01', '2026-12-01')).toBeNull();
  });
});
