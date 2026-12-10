import { TestBed } from '@angular/core/testing';
import { PatientDisposition } from './patient-view.disposition';
import { PinStepUp, type PinStepUpResult } from './pin-step-up';

function setup(inputs: Record<string, unknown> = {}, answers: PinStepUpResult[] = ['ok']) {
  const pins: string[] = [];
  TestBed.configureTestingModule({
    providers: [
      {
        provide: PinStepUp,
        useValue: { confirm: async (pin: string) => (pins.push(pin), answers.shift() ?? 'ok') },
      },
    ],
  });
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
  const typePin = (pin: string) => {
    const field = el.querySelector<HTMLInputElement>('input[type="password"]')!;
    field.value = pin;
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
  };
  /** Clicks, then lets the (fake) server answer the PIN step. */
  const confirm = async (text: string) => {
    click(text);
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return { el, button, click, typePin, confirm, recorded, pins };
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

  it('never records a death without its own confirm step naming the token, and going back records nothing', async () => {
    const { el, click, typePin, confirm, recorded, pins } = setup();
    expect(el.querySelector('[role="radiogroup"]')!.textContent).not.toContain('Died in ED');
    click('Died in ED');
    expect(recorded).toEqual([]);
    expect(el.querySelector('[role="alertdialog"]')!.textContent).toContain(
      'Confirm: Died in ED · token 014',
    );
    click('Go back');
    expect(el.querySelector('[role="alertdialog"]')).toBeNull();
    expect(recorded).toEqual([]);
    click('Brought dead');
    typePin('4821');
    await confirm('Confirm Brought dead');
    expect(pins).toEqual(['4821']);
    expect(recorded).toEqual(['brought_dead']);
  });

  it("asks for the doctor's own PIN again; without four digits nothing is checked or recorded (ADR 0027 §2)", async () => {
    const { el, click, typePin, confirm, recorded, pins } = setup();
    click('Died in ED');
    expect(document.activeElement).toBe(el.querySelector('input[type="password"]'));
    await confirm('Confirm Died in ED');
    expect(el.textContent).toContain('Enter your 4-digit PIN');
    typePin('48');
    await confirm('Confirm Died in ED');
    expect(pins).toEqual([]);
    expect(recorded).toEqual([]);
  });

  it('a wrong PIN records nothing and lets the doctor try again; the right one records the death once', async () => {
    const { el, typePin, click, confirm, recorded, pins } = setup({}, ['wrong', 'ok']);
    click('Died in ED');
    typePin('1111');
    await confirm('Confirm Died in ED');
    expect(el.textContent).toContain('PIN not accepted');
    expect(recorded).toEqual([]);
    typePin('4821');
    await confirm('Confirm Died in ED');
    await confirm('Confirm Died in ED');
    expect(pins).toEqual(['1111', '4821']);
    expect(recorded).toEqual(['died_in_ed']);
  });

  it('offline, a death is not recorded here: the paper death register is kept and the patient stays living (ADR 0027 §3)', async () => {
    const { el, typePin, click, confirm, recorded } = setup({}, ['offline']);
    click('Died in ED');
    typePin('4821');
    await confirm('Confirm Died in ED');
    expect(el.querySelector('[role="alert"]')!.textContent).toContain('paper death register');
    expect(recorded).toEqual([]);
  });

  it('after five wrong PINs it says to sign in with the password, and records nothing', async () => {
    const { el, typePin, click, confirm, recorded } = setup({}, ['blocked']);
    click('Brought dead');
    typePin('0000');
    await confirm('Confirm Brought dead');
    expect(el.textContent).toContain('sign in with your password');
    expect(recorded).toEqual([]);
  });

  it('a session that has ended says to sign in again, not "no connection"', async () => {
    const { el, typePin, click, confirm, recorded } = setup({}, ['signed_out']);
    click('Died in ED');
    typePin('4821');
    await confirm('Confirm Died in ED');
    expect(el.textContent).toContain('Sign in again');
    expect(el.textContent).not.toContain('No connection');
    expect(recorded).toEqual([]);
  });

  it('says under the death actions that the paper register is the legal record (ADR 0027 §6)', () => {
    const { el, click } = setup();
    expect(el.textContent).toContain(
      'The paper register is the legal record. This app records and reminds.',
    );
    click('Died in ED');
    expect(el.querySelector('[role="alertdialog"]')!.textContent).toContain(
      'The paper register is the legal record.',
    );
  });

  it('shows no control to a nurse', () => {
    expect(setup({ isDoctor: false }).el.querySelectorAll('button')).toHaveLength(0);
  });

  it('shows no control on an arrival closed elsewhere', () => {
    const closed = setup({ closed: true });
    expect(closed.el.querySelectorAll('button')).toHaveLength(0);
    expect(closed.el.textContent).toContain('Arrival closed');
  });
});
