import type { Locator } from '@playwright/test';

/**
 * Visible text set smaller than `min` px inside `root` (DESIGN.md: never below 14 px on a laptop), as "size px: text"
 * lines, so a failing check names what is too small. Screen-reader-only text (1 px boxes) is skipped.
 */
export function smallText(root: Locator, min = 14): Promise<string[]> {
  return root.evaluate((el, min) => {
    const out: string[] = [];
    const walker = document.createTreeWalker(el, NodeFilter.SHOW_TEXT);
    for (let n = walker.nextNode(); n; n = walker.nextNode()) {
      const text = n.textContent?.trim();
      const parent = n.parentElement;
      if (!text || !parent) continue;
      const box = parent.getBoundingClientRect();
      if (box.width <= 1 || box.height <= 1) continue;
      const style = getComputedStyle(parent);
      if (style.visibility === 'hidden' || style.display === 'none') continue;
      const size = parseFloat(style.fontSize);
      if (size < min) out.push(`${size}px: ${text.slice(0, 40)}`);
    }
    return out;
  }, min);
}
