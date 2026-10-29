import { TestBed } from '@angular/core/testing';
import { SyncStatusChip } from './sync-status-chip';

function render(inputs: Record<string, unknown>): string {
  const fixture = TestBed.createComponent(SyncStatusChip);
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  fixture.detectChanges();
  return (fixture.nativeElement as HTMLElement).textContent!.replace(/\s+/g, ' ').trim();
}

describe('SyncStatusChip', () => {
  it.each([
    ['live', 'Live'],
    ['connecting', 'Connecting to live server…'],
    ['polling', 'Updates every 10 s'],
  ])('shows %s', (state, text) => {
    expect(render({ state })).toBe(text);
  });

  it('shows the age of the data when offline', () => {
    expect(render({ state: 'offline', lastDataAt: 0, now: 3 * 60_000 + 5_000 })).toBe(
      'Offline · data from 3 min ago',
    );
  });

  it('shows the queue and conflicts', () => {
    expect(render({ state: 'offline', pending: 4, conflicts: 1 })).toBe(
      'Offline · 4 to send · 1 conflict',
    );
    expect(render({ state: 'live', rejected: 2 })).toBe('Live · 2 not accepted');
  });

  it('switches to the unsynced style while the alarm is on', () => {
    const fixture = TestBed.createComponent(SyncStatusChip);
    fixture.componentRef.setInput('state', 'offline');
    fixture.componentRef.setInput('alarm', true);
    fixture.detectChanges();
    expect(
      (fixture.nativeElement as HTMLElement)
        .querySelector('.status-chip')!
        .getAttribute('data-status'),
    ).toBe('unsynced');
  });
});
