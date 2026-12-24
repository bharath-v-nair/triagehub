import { ElementRef, Injector, afterNextRender, inject } from '@angular/core';

/**
 * Keeps the keyboard on the work when a button disappears under it. `to` moves the focus to the first selector found on the
 * screen; `ifLost` does so only when the focus is nowhere, so it never takes it from a person who has gone on.
 */
export function keepFocus() {
  const host = inject<ElementRef<HTMLElement>>(ElementRef).nativeElement;
  const injector = inject(Injector);
  const move = (selectors: string[], onlyIfLost: boolean) =>
    afterNextRender(
      () => {
        const at = document.activeElement;
        if (onlyIfLost && at && at !== document.body) return;
        for (const s of selectors) {
          const found = host.querySelector<HTMLElement>(s);
          if (found) return found.focus();
        }
      },
      { injector },
    );
  return {
    to: (...selectors: string[]) => move(selectors, false),
    ifLost: (...selectors: string[]) => move(selectors, true),
  };
}
