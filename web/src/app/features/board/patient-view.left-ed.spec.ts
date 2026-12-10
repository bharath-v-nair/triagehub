import { TestBed } from '@angular/core/testing';
import { PatientLeftEd } from './patient-view.left-ed';

const NOW = Date.parse('2026-12-10T10:00:00Z');
const ago = (min: number) => new Date(NOW - min * 60_000).toISOString();

function setup(inputs: Record<string, unknown> = {}) {
  const fixture = TestBed.createComponent(PatientLeftEd);
  fixture.componentRef.setInput('canRecord', true);
  fixture.componentRef.setInput('token', '014');
  fixture.componentRef.setInput('now', NOW);
  fixture.componentRef.setInput('decision', { admitted: false, word: 'Discharged', at: ago(25) });
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  let sent = 0;
  fixture.componentInstance.record.subscribe(() => sent++);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const button = (text: string) =>
    [...el.querySelectorAll('button')].find((b) => b.textContent!.trim() === text) as
      HTMLButtonElement | undefined;
  const click = (text: string) => {
    button(text)!.click();
    fixture.detectChanges();
  };
  return { el, button, click, sent: () => sent };
}

describe('PatientLeftEd (ADR 0025: the decision, then the patient leaves)', () => {
  it('says the decision and how long since, and records Left ED only after its confirm step, once', () => {
    const { el, click, button, sent } = setup();
    expect(el.textContent).toContain('Discharged 25 min ago · not left yet');
    click('Left ED');
    expect(sent()).toBe(0);
    expect(el.querySelector('[role="alertdialog"]')!.textContent).toContain(
      'Confirm: token 014 has left the ED',
    );
    expect(document.activeElement?.textContent?.trim()).toBe('Confirm Left ED');
    click('Confirm Left ED');
    expect(button('Confirm Left ED')!.disabled).toBe(true);
    button('Confirm Left ED')!.click();
    expect(sent()).toBe(1);
  });

  it('going back records nothing', () => {
    const { el, click, sent } = setup();
    click('Left ED');
    click('Go back');
    expect(el.querySelector('[role="alertdialog"]')).toBeNull();
    expect(sent()).toBe(0);
  });

  it('an admitted patient shows the boarding clock: waiting for a bed', () => {
    const { el } = setup({ decision: { admitted: true, word: 'Admitted · ICU', at: ago(130) } });
    expect(el.textContent).toContain('Admitted · ICU 2 h 10 ago · waiting for a bed');
  });

  it('fail safe: a decision with an unknown kind or no time still offers Left ED', () => {
    const { el, button } = setup({ decision: { admitted: false, word: null, at: '' } });
    expect(el.textContent).toContain('Decided · not left yet');
    expect(button('Left ED')).toBeDefined();
  });

  it('shows no control to anyone else; once left or queued, says so', () => {
    expect(setup({ canRecord: false }).el.querySelectorAll('button')).toHaveLength(0);
    const queued = setup({ queued: { pending: true } });
    expect(queued.el.querySelectorAll('button')).toHaveLength(0);
    expect(queued.el.textContent).toContain('Left ED recorded here · not sent yet');
    const left = setup({ leftEdAt: '2026-12-10T09:50:00Z' });
    expect(left.el.querySelectorAll('button')).toHaveLength(0);
    expect(left.el.textContent).toContain('Left the ED at');
  });
});
