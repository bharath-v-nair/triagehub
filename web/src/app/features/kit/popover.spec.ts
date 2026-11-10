import { Component } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { PopoverButton } from './popover';

@Component({
  imports: [PopoverButton],
  template: `<th-popover-button label="Key" panelLabel="Board key"
    ><p>Inside</p></th-popover-button
  >`,
})
class Host {}

describe('PopoverButton', () => {
  function render() {
    const fixture = TestBed.createComponent(Host);
    fixture.detectChanges();
    const el = fixture.nativeElement as HTMLElement;
    return {
      host: el.querySelector('th-popover-button')!,
      button: el.querySelector('button')!,
      panel: el.querySelector<HTMLElement>('[role="dialog"]')!,
    };
  }

  it('opens its own panel natively and names it', () => {
    const { button, panel } = render();
    expect(button.textContent?.trim()).toBe('Key');
    expect(button.getAttribute('popovertarget')).toBe(panel.id);
    expect(panel.getAttribute('popover')).toBe('auto');
    expect(panel.getAttribute('aria-label')).toBe('Board key');
    expect(panel.textContent).toContain('Inside');
  });

  it('puts no native tooltip over the button or the panel', () => {
    const { host, button } = render();
    expect(host.hasAttribute('title')).toBe(false);
    expect(button.hasAttribute('title')).toBe(false);
  });

  it('gives each panel its own id', () => {
    expect(render().panel.id).not.toBe(render().panel.id);
  });
});
