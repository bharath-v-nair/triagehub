import { describe, expect, it } from 'vitest';
import { reportHeaders } from './device-report';

describe('device report headers (S7, N33)', () => {
  const now = Date.parse('2026-11-10T04:30:00Z');

  it('reports an empty queue as backlog 0 with no age', () => {
    expect(reportHeaders({ unsent: 0, oldestUnsentAt: null, storage: 'protected' }, now)).toEqual({
      'X-Sync-Backlog': '0',
      'X-Storage-Persisted': '1',
    });
  });

  it('reports the age of the oldest unsent command in whole seconds, not a device time', () => {
    expect(
      reportHeaders({ unsent: 2, oldestUnsentAt: now - 90_500, storage: 'not-protected' }, now),
    ).toEqual({ 'X-Sync-Backlog': '2', 'X-Sync-Oldest-Age': '90', 'X-Storage-Persisted': '0' });
  });

  it('never sends a negative age when the clock stepped back', () => {
    expect(
      reportHeaders({ unsent: 1, oldestUnsentAt: now + 5_000, storage: 'unsupported' }, now),
    ).toEqual({ 'X-Sync-Backlog': '1', 'X-Sync-Oldest-Age': '0' });
  });

  it('sends the backlog without an age when the age is unknown, so the server counts from now', () => {
    expect(reportHeaders({ unsent: 3, oldestUnsentAt: null, storage: 'unsupported' }, now)).toEqual(
      {
        'X-Sync-Backlog': '3',
      },
    );
  });
});
