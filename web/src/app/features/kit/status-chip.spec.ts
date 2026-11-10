import { TestBed } from '@angular/core/testing';
import { StatusChip, type StatusItem } from './status-chip';

const items: StatusItem[] = [
  {
    tone: 'critical',
    icon: 'timer',
    short: '15 min over',
    full: 'Critical: 15 min over the Red target.',
  },
  {
    tone: 'late',
    icon: 'alert',
    short: 'Re-triage 6 min late',
    full: 'Re-triage overdue by 6 min.',
  },
];

function render(list: StatusItem[], pulse = false) {
  const fixture = TestBed.createComponent(StatusChip);
  fixture.componentRef.setInput('items', list);
  fixture.componentRef.setInput('pulse', pulse);
  fixture.detectChanges();
  const el = fixture.nativeElement as HTMLElement;
  return { el, button: el.querySelector('button')!, tip: el.querySelector('[role="tooltip"]')! };
}

describe('StatusChip', () => {
  it('shows the most urgent item and counts the rest', () => {
    const { button } = render(items);
    expect(button.textContent!.replace(/\s+/g, ' ').trim()).toBe('15 min over +1');
    expect(button.dataset['tone']).toBe('critical');
  });

  it('describes the button with every full sentence, so nothing is hover-only', () => {
    const { button, tip } = render(items);
    expect(button.getAttribute('aria-describedby')).toBe(tip.id);
    expect(tip.textContent).toContain('Critical: 15 min over the Red target.');
    expect(tip.textContent).toContain('Re-triage overdue by 6 min.');
  });

  it('pulses only when asked', () => {
    expect(render(items).button.classList).not.toContain('pulse');
    expect(render(items, true).button.classList).toContain('pulse');
  });
});
