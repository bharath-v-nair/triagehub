import { TestBed } from '@angular/core/testing';
import { LiveStatus } from './live-status';

function render(inputs: Record<string, unknown>) {
  const fixture = TestBed.createComponent(LiveStatus);
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const button = el.querySelector('button')!;
  return {
    /** What a sighted person reads without hovering. */
    words: el.querySelector('.words')?.textContent?.replace(/\s+/g, ' ').trim() ?? '',
    name: button.getAttribute('aria-label'),
    /** The tooltip's sentence, when the name is only the visible words. */
    tip: button.getAttribute('aria-describedby')
      ? el.querySelector(`#${button.getAttribute('aria-describedby')}`)!.textContent!.trim()
      : null,
    live: el.querySelector('[role="status"]')!.textContent!.trim(),
    state: el.querySelector('[data-state]')!.getAttribute('data-state'),
  };
}

describe('LiveStatus', () => {
  it('is a quiet dot while live and nothing waits to be sent; the sentence is its accessible name', () => {
    expect(render({ state: 'live' })).toEqual({
      words: '',
      name: 'Live updates: connected',
      tip: null,
      live: 'Live updates: connected',
      state: 'live',
    });
  });

  it.each([
    ['connecting', 'Not live · connecting…', 'Connecting to the live server…'],
    ['polling', 'Not live · every 10 s', 'No live connection · checking for updates every 10 s'],
  ])(
    'keeps words on screen when %s, named by those words (never hover-only)',
    (state, words, tip) => {
      expect(render({ state })).toMatchObject({ words, name: words, tip, live: words, state });
    },
  );

  it('shows the age of the data when offline', () => {
    const r = render({ state: 'offline', lastDataAt: 0, now: 3 * 60_000 + 5_000 });
    expect(r.words).toBe('Offline · data from 3 min ago');
    expect(r.name).toBe('Offline · data from 3 min ago');
    expect(r.tip).toBe(
      'Offline · data from 3 min ago. Work is saved on this device and sent when the connection returns.',
    );
  });

  it('shows the queue and conflicts, also while live', () => {
    expect(render({ state: 'offline', pending: 4, conflicts: 1 }).words).toBe(
      'Offline · 4 to send · 1 conflict',
    );
    const live = render({ state: 'live', rejected: 2 });
    expect(live.words).toBe('2 not accepted');
    expect(live.name).toBe('2 not accepted');
    expect(live.tip).toBe('Live updates: connected · 2 not accepted');
  });

  it('switches to the unsynced style while the alarm is on', () => {
    expect(render({ state: 'offline', alarm: true }).state).toBe('unsynced');
  });
});
