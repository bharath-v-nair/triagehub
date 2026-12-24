import type { Page } from '@playwright/test';

/**
 * Switches the dark colours on or off and ends the colour changes that this starts. Text changes at once and a button's
 * background needs 150 ms, so a contrast check in between sees light text on a light button, which no person can catch.
 */
export async function setDark(page: Page, dark = true) {
  await page.evaluate((on) => {
    document.documentElement.classList.toggle('dark', on);
    // An inherited colour can start a change in a child when the parent's ends: go on until none is left.
    for (let round = 0; round < 20; round++) {
      const changes = document.getAnimations().filter((a) => a instanceof CSSTransition);
      if (changes.length === 0) return;
      changes.forEach((change) => change.finish());
    }
    throw new Error('The colour changes do not end');
  }, dark);
}
