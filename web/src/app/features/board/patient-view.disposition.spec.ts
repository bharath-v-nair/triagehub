import { TestBed } from '@angular/core/testing';
import { PatientDisposition } from './patient-view.disposition';

function setup(inputs: Record<string, unknown> = {}) {
  const fixture = TestBed.createComponent(PatientDisposition);
  fixture.componentRef.setInput('isDoctor', true);
  fixture.componentRef.setInput('token', '014');
  for (const [k, v] of Object.entries(inputs)) fixture.componentRef.setInput(k, v);
  const recorded: string[] = [];
  fixture.componentInstance.record.subscribe((k) => recorded.push(k));
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const button = (text: string) =>
    [...el.querySelectorAll('button')].find((b) => b.textContent!.trim() === text) as
      HTMLButtonElement | undefined;
  const click = (text: string) => {
    button(text)!.click();
    fixture.detectChanges();
  };
  return { el, button, click, recorded };
}

describe('PatientDisposition', () => {
  it('records a living outcome once, however often it is clicked', () => {
    const { click, button, recorded } = setup();
    click('Discharged');
    click('Record: Discharged');
    expect(button('Record: Discharged')!.disabled).toBe(true);
    button('Record: Discharged')!.click();
    expect(recorded).toEqual(['discharged']);
  });

  it('never records a death without its own confirm step naming the token, and going back records nothing', () => {
    const { el, click, recorded } = setup();
    expect(el.querySelector('[role="radiogroup"]')!.textContent).not.toContain('Died in ED');
    click('Died in ED');
    expect(recorded).toEqual([]);
    expect(el.querySelector('[role="alertdialog"]')!.textContent).toContain(
      'Confirm: Died in ED · token 014',
    );
    expect(document.activeElement?.textContent?.trim()).toBe('Confirm Died in ED');
    click('Go back');
    expect(el.querySelector('[role="alertdialog"]')).toBeNull();
    expect(recorded).toEqual([]);
    click('Brought dead');
    click('Confirm Brought dead');
    expect(recorded).toEqual(['brought_dead']);
  });

  it('shows no control to a nurse, and none on an arrival closed elsewhere', () => {
    expect(setup({ isDoctor: false }).el.querySelectorAll('button')).toHaveLength(0);
    const closed = setup({ closed: true });
    expect(closed.el.querySelectorAll('button')).toHaveLength(0);
    expect(closed.el.textContent).toContain('Arrival closed');
  });
});
