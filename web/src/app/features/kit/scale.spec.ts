import { TestBed } from '@angular/core/testing';
import { Scale } from './scale';

function render(value: string) {
  const fixture = TestBed.createComponent(Scale);
  const seen: string[] = [];
  fixture.componentRef.setInput('value', value);
  fixture.componentRef.setInput('label', 'Pain (0–10)');
  fixture.componentRef.setInput('min', 0);
  fixture.componentRef.setInput('max', 10);
  fixture.componentInstance.valueChange.subscribe((v) => seen.push(v));
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  const group = el.querySelector('[role="radiogroup"]')!;
  const options = Array.from(el.querySelectorAll<HTMLButtonElement>('[role="radio"]'));
  return { fixture, group, options, seen };
}

describe('Scale', () => {
  it('offers every whole number from min to max as one radio group, named by the label', () => {
    const { group, options } = render('');
    expect(group.getAttribute('aria-label')).toBe('Pain (0–10)');
    expect(options.map((o) => o.textContent!.trim())).toEqual(
      Array.from({ length: 11 }, (_, i) => String(i)),
    );
    expect(options.every((o) => o.getAttribute('aria-checked') === 'false')).toBe(true);
  });

  it('one tap picks a value', () => {
    const { options, seen } = render('');
    options[7].click();
    expect(seen).toEqual(['7']);
  });

  it('shows the current value as checked, and a second tap on it clears the answer', () => {
    const { options, seen } = render('4');
    expect(options[4].getAttribute('aria-checked')).toBe('true');
    options[4].click();
    expect(seen).toEqual(['']);
  });

  it('a value it does not offer is not shown as any answer', () => {
    const { options } = render('12');
    expect(options.some((o) => o.getAttribute('aria-checked') === 'true')).toBe(false);
  });

  it('is one tab stop: the chosen value (or the first) is focusable, arrows move and pick', () => {
    const { options, seen } = render('4');
    expect(options.map((o) => o.tabIndex).filter((t) => t === 0)).toHaveLength(1);
    expect(options[4].tabIndex).toBe(0);
    options[4].dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowRight', bubbles: true }));
    options[4].dispatchEvent(new KeyboardEvent('keydown', { key: 'ArrowLeft', bubbles: true }));
    expect(seen).toEqual(['5', '3']);
    const blank = render('');
    expect(blank.options[0].tabIndex).toBe(0);
  });
});
