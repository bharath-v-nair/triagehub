import { TestBed } from '@angular/core/testing';
import { PatientCall } from './patient-view.call';

function setup(inputs: Record<string, unknown> = {}) {
  const fixture = TestBed.createComponent(PatientCall);
  fixture.componentRef.setInput('canRecord', true);
  fixture.componentRef.setInput('token', '104');
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  const out = { call: 0, stillHere: 0, confirmLeft: 0 };
  fixture.componentInstance.call.subscribe(() => out.call++);
  fixture.componentInstance.stillHere.subscribe(() => out.stillHere++);
  fixture.componentInstance.confirmLeft.subscribe(() => out.confirmLeft++);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const button = (text: string) =>
    [...el.querySelectorAll('button')].find((b) => b.textContent!.trim().startsWith(text)) as
      HTMLButtonElement | undefined;
  const click = (text: string) => {
    button(text)!.click();
    fixture.detectChanges();
  };
  return { el, button, click, fixture, out };
}

describe('PatientCall (ADR 0026: three calls, presumed left, a nurse confirms)', () => {
  it('a call counts; the panel says how many more before a hall check', () => {
    const { el, click, out } = setup({ calls: 1, lastCalledAt: '2026-12-10T10:02:00Z' });
    expect(el.textContent).toContain('Called 1×');
    expect(el.textContent).toContain('2 more before a check of the waiting area');
    click('Call token 104');
    expect(out.call).toBe(1);
    expect(el.querySelector('[data-testid="presumed-left"]')).toBeNull();
  });

  it('after 3 unanswered calls: presumed left, with still here and a confirm step naming the token', () => {
    const { el, click, button, out } = setup({ calls: 3, presumedLeft: true });
    expect(el.querySelector('[data-testid="presumed-left"]')!.textContent).toContain(
      'Presumed left · check the waiting area',
    );
    expect(el.textContent).toContain('keeps their zone, place and re-triage timer');
    click('Still here');
    expect(out.stillHere).toBe(1);
    click('Confirm left…');
    expect(out.confirmLeft).toBe(0);
    expect(el.querySelector('.pc-confirm')!.textContent).toContain(
      'Confirm: left without being seen · token 104',
    );
    // Focus on the question, never on the button that can't be undone.
    expect(document.activeElement?.id).toBe('pc-ct');
    click('Confirm left');
    expect(button('Confirm left')!.disabled).toBe(true);
    button('Confirm left')!.click();
    expect(out.confirmLeft).toBe(1);
  });

  it('Go back leaves the patient as they were', () => {
    const { el, click, out } = setup({ calls: 3, presumedLeft: true });
    click('Confirm left…');
    click('Go back');
    expect(out.confirmLeft).toBe(0);
    expect(el.querySelector('[data-testid="presumed-left"]')).not.toBeNull();
  });

  it('only a nurse or doctor gets the buttons', () => {
    const { el } = setup({ canRecord: false, calls: 3, presumedLeft: true });
    expect(el.querySelectorAll('button').length).toBe(0);
    expect(el.textContent).toContain('A nurse or doctor checks the waiting area');
  });

  it('once confirmed it says so, with the time, and offers nothing more', () => {
    const { el } = setup({ leftAt: '2026-12-10T10:20:00Z', calls: 3, presumedLeft: true });
    expect(el.querySelector('[data-testid="lwbs-done"]')!.textContent).toContain(
      'Left without being seen',
    );
    expect(el.querySelectorAll('button').length).toBe(0);
  });

  it('a call queued here and not sent yet says so', () => {
    const { el } = setup({ calls: 1, pendingCalls: 1 });
    expect(el.textContent).toContain('not sent yet');
  });

  it('a call made offline before the server counted any still shows (no "Not called yet")', () => {
    const { el } = setup({ calls: 0, pendingCalls: 2 });
    expect(el.textContent).toContain('2 not sent yet');
    expect(el.textContent).not.toContain('Not called yet');
  });
});
