import { TestBed } from '@angular/core/testing';
import { Stepper, step } from './stepper';

const GCS = { min: 3, max: 15, start: 15 };

describe('step', () => {
  it('starts a blank field at its start value on +, and − on a blank does nothing (a brush never fills a reading)', () => {
    expect(step('', 1, GCS)).toBe('15');
    expect(step('  ', 1, { min: 0, max: 30, start: 0 })).toBe('0');
    expect(step('', -1, GCS)).toBe('');
  });

  it('moves one step and stops at the limits', () => {
    expect(step('14', -1, GCS)).toBe('13');
    expect(step('15', 1, GCS)).toBe('15');
    expect(step('3', -1, GCS)).toBe('3');
  });

  it('brings a typed value outside the range back to the nearest limit, never past the other one', () => {
    expect(step('2', 1, GCS)).toBe('3');
    expect(step('40', -1, GCS)).toBe('15');
  });

  it('leaves anything that is not a whole number as typed: a tap never overwrites what it cannot read', () => {
    expect(step('1x', 1, GCS)).toBe('1x');
    expect(step('12.5', 1, GCS)).toBe('12.5');
  });
});

function render(value: string, label = 'GCS', o: Partial<typeof GCS> = {}) {
  const fixture = TestBed.createComponent(Stepper);
  const seen: string[] = [];
  fixture.componentRef.setInput('value', value);
  fixture.componentRef.setInput('label', label);
  fixture.componentRef.setInput('inputId', 'tf-gcs');
  fixture.componentRef.setInput('min', o.min ?? GCS.min);
  fixture.componentRef.setInput('max', o.max ?? GCS.max);
  fixture.componentRef.setInput('start', o.start ?? GCS.start);
  fixture.componentRef.setInput('unit', '/15');
  fixture.componentInstance.valueChange.subscribe((v) => seen.push(v));
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const [down, up] = Array.from(el.querySelectorAll('button'));
  return { fixture, el, down, up, input: el.querySelector('input')!, seen };
}

describe('Stepper', () => {
  it('names the field and both buttons, so a screen reader and a test find them by label', () => {
    const { input, down, up } = render('12');
    expect(input.id).toBe('tf-gcs');
    expect(input.getAttribute('aria-label')).toBe('GCS');
    expect(down.getAttribute('aria-label')).toBe('GCS, 1 less');
    expect(up.getAttribute('aria-label')).toBe('GCS, 1 more');
  });

  it('emits the stepped value on a tap', () => {
    const { down, up, seen } = render('12');
    down.click();
    up.click();
    expect(seen).toEqual(['11', '13']);
  });

  it('passes typed text through unchanged (typing is never corrected for the nurse)', () => {
    const { input, seen } = render('');
    input.value = '2';
    input.dispatchEvent(new Event('input'));
    expect(seen).toEqual(['2']);
  });

  it('marks − off on a blank field, and a tap on it does nothing', () => {
    const { down, up, seen } = render('');
    expect(down.getAttribute('aria-disabled')).toBe('true');
    expect(up.getAttribute('aria-disabled')).toBeNull();
    down.click();
    expect(seen).toEqual([]);
  });

  it('marks the button that would go past a limit off, but keeps it focusable (focus never drops)', () => {
    const { down, up } = render('3');
    expect(down.getAttribute('aria-disabled')).toBe('true');
    expect(down.disabled).toBe(false);
    expect(up.getAttribute('aria-disabled')).toBeNull();
    const top = render('15');
    expect(top.up.getAttribute('aria-disabled')).toBe('true');
  });

  it('shows the placeholder and the unit', () => {
    const { input, el } = render('');
    expect(input.placeholder).toBe('—');
    expect(el.textContent).toContain('/15');
  });
});
