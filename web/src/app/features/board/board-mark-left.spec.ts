import { TestBed } from '@angular/core/testing';
import { CommandService } from '../../core/sync/command.service';
import { LiveDb } from '../../core/store/live-db';
import { BoardMarkLeft } from './board-mark-left';
import type { BoardRow } from './board';

const row = (o: Partial<BoardRow> = {}) =>
  ({
    arrivalId: 'a-1',
    token: '090',
    tokenDay: null,
    seen: false,
    zone: 'yellow',
    arrivedAt: '2026-12-01T00:00:00Z',
    waitingMin: 3 * 24 * 60,
    decision: null,
    ...o,
  }) as unknown as BoardRow;

function setup(r: BoardRow, send: () => Promise<unknown>) {
  TestBed.configureTestingModule({
    providers: [
      { provide: CommandService, useValue: { send } },
      { provide: LiveDb, useValue: { outbox: { get: () => Promise.resolve(undefined) } } },
    ],
  });
  const fixture = TestBed.createComponent(BoardMarkLeft);
  fixture.componentRef.setInput('row', r);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const q = (id: string) => el.querySelector(`[data-testid="${id}"]`) as HTMLButtonElement | null;
  return { el, q, fixture };
}

describe('BoardMarkLeft (ADR 0026 §6)', () => {
  it('one tap opens a confirm step naming the token, with focus on Confirm; nothing is sent yet', () => {
    let sent = 0;
    const { el, q, fixture } = setup(row(), () => (sent++, Promise.resolve({ id: 'c-1' })));
    q('mark-left')!.click();
    fixture.detectChanges();
    expect(el.textContent).toContain('Has 090 left?');
    // Focus on the question, never on the button that can't be undone.
    expect(document.activeElement?.textContent).toContain('Has 090 left?');
    expect(sent).toBe(0);
  });

  it('a doctor-seen row gets no button', () => {
    const { el, q } = setup(row({ seen: true }), () => Promise.resolve({ id: 'c-1' }));
    expect(q('mark-left')).toBeNull();
    expect(el.textContent).toContain('the doctor records it');
  });

  it('a send that fails takes the mark back and says why', async () => {
    const { el, q, fixture } = setup(row(), () => Promise.reject(new Error('Offline store full.')));
    q('mark-left')!.click();
    fixture.detectChanges();
    q('mark-left-confirm')!.click();
    await fixture.whenStable();
    fixture.detectChanges();
    expect(q('marked-left')).toBeNull();
    expect(el.querySelector('[role="alert"]')!.textContent).toContain('Not marked left');
  });
});
