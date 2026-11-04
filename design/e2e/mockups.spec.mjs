// Every mockup screen × state × theme at its device size: axe clean (N27), no sideways scroll,
// status never by colour alone, 48 px touch targets on touch devices, no patient data when locked,
// display tokens at least 8% of screen height and no names on the display (N28); S6 per ADR 0016.
import { test, expect } from '@playwright/test';
import AxeBuilder from '@axe-core/playwright';
import { cases, kit, devices } from '../mockups/js/manifest.js';
import { patientNames, arrivals, peakExtra } from '../mockups/js/data.js';

const interactive = [
  'button', 'a[href]', 'input:not([type=hidden])', 'select', 'textarea',
  '[role=button]', '[role=tab]', '[role=radio]', '[role=checkbox]', '[role=switch]', '[role=option]',
].join(',');

async function open(page, url, { width, height }) {
  await page.setViewportSize({ width, height });
  await page.goto(url);
  await page.locator('html[data-ready]').waitFor({ state: 'attached' });
}

async function axe(page) {
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa', 'wcag22aa'])
    .analyze();
  const summary = violations.map((v) => `${v.id}: ${v.nodes.map((n) => n.target.join(' ')).slice(0, 3).join(' | ')}`);
  expect(summary, 'axe violations').toEqual([]);
}

async function noSidewaysScroll(page) {
  const overflow = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(overflow, 'page scrolls sideways').toBeLessThanOrEqual(0);
}

async function smallTargets(page) {
  return page.evaluate((sel) => [...document.querySelectorAll(sel)]
    .filter((el) => el.offsetParent !== null && !el.closest('[data-no-touch], .sr-only'))
    .map((el) => ({ el, r: el.getBoundingClientRect() }))
    .filter(({ r }) => r.width > 0 && (r.width < 48 || r.height < 48))
    .map(({ el, r }) => `${el.tagName.toLowerCase()} "${(el.textContent || el.getAttribute('aria-label') || '').trim().slice(0, 30)}" ${Math.round(r.width)}×${Math.round(r.height)}`),
  interactive);
}

for (const c of cases()) {
  test(`${c.screen} ${c.state} ${c.theme} ${c.device}`, async ({ page }) => {
    await open(page, c.url, c);
    await axe(page);
    await noSidewaysScroll(page);

    const silent = await page.evaluate(() => [...document.querySelectorAll('[data-zone],[data-timer],[data-status]')]
      .filter((el) => el.offsetParent !== null && !(el.textContent || '').trim() && !el.getAttribute('aria-label'))
      .map((el) => el.outerHTML.slice(0, 80)));
    expect(silent, 'status shown by colour alone').toEqual([]);

    if (c.touch) expect(await smallTargets(page), 'touch targets under 48 px').toEqual([]);

    const bodyText = await page.locator('body').innerText();
    if (c.state === 'locked' || c.screen === 's6') {
      const shown = patientNames.filter((n) => bodyText.includes(n));
      expect(shown, 'patient names visible').toEqual([]);
    }

    if (c.screen === 'wb') {
      // ADR 0019 §10: tokens only on the staff wall board; no names, no complaints.
      expect(patientNames.filter((n) => bodyText.includes(n)), 'patient names on the wall board').toEqual([]);
      const complaints = [...new Set(arrivals.concat(peakExtra).map((a) => a.complaint))];
      expect(complaints.filter((t) => bodyText.includes(t)), 'complaints on the wall board').toEqual([]);
    }

    if (c.screen === 's6') {
      // ADR 0016: no Red panel or count; at most 3 rows (6 tokens) per panel; the call banner never pages.
      expect(await page.locator('[data-zone=red], [data-panel=red]').count(), 'Red shown on the display').toBe(0);
      expect(bodyText, 'Red named on the display').not.toMatch(/\bRed\b/);
      for (const n of await page.locator('[data-panel] ol').evaluateAll((els) => els.map((el) => el.children.length))) {
        expect(n, 'tokens in one panel page').toBeLessThanOrEqual(6);
      }
      expect(await page.locator('.display-banner [aria-label^="Page"]').count(), 'call banner pages').toBe(0);
    }

    if (c.screen === 's6' && ['default', 'call', 'recall', 'ml-first', 'busy', 'shifted', 'offline'].includes(c.state)) {
      const sizes = await page.locator('[data-token]').evaluateAll((els) =>
        els.map((el) => parseFloat(getComputedStyle(el).fontSize)));
      expect(sizes.length).toBeGreaterThan(0);
      for (const s of sizes) expect(s).toBeGreaterThanOrEqual(0.08 * c.height);
    }
  });
}

for (const theme of kit.themes) {
  for (const device of kit.devices) {
    test(`kit ${theme} ${device}`, async ({ page }) => {
      const d = devices[device];
      await open(page, `kit.html?theme=${theme}&device=${device}`, d);
      await axe(page);
      await noSidewaysScroll(page);
      if (d.touch) expect(await smallTargets(page), 'touch targets under 48 px').toEqual([]);
    });
  }
}

test('the token slip is 80 mm wide with the token as its largest text', async ({ page }) => {
  await open(page, 'screen.html?s=s2&state=slip&theme=light&device=desk', devices.desk);
  const slip = page.locator('[data-slip]');
  const box = await slip.boundingBox();
  expect(Math.abs(box.width - 302)).toBeLessThanOrEqual(2); // 80 mm at 96 dpi
  const sizes = await slip.locator('*').evaluateAll((els) => els.map((el) => ({
    token: el.hasAttribute('data-token'), size: parseFloat(getComputedStyle(el).fontSize),
  })));
  const tokenSize = Math.max(...sizes.filter((s) => s.token).map((s) => s.size));
  const others = Math.max(...sizes.filter((s) => !s.token).map((s) => s.size));
  expect(tokenSize).toBeGreaterThan(others * 2);
});

test('the critical pulse plays once and is off under reduced motion', async ({ page }) => {
  // The UI kit shows every timer state (realistic board data has no critical wait, F21).
  await open(page, 'kit.html?theme=light&device=laptop', devices.laptop);
  const pulse = page.locator('[data-timer=critical]').first();
  expect(await pulse.evaluate((el) => getComputedStyle(el).animationIterationCount)).toBe('1');
  await page.emulateMedia({ reducedMotion: 'reduce' });
  expect(await pulse.evaluate((el) => getComputedStyle(el).animationName)).toBe('none');
});

test('the confirm-patient step shows token, name, age and sex before save (H8)', async ({ page }) => {
  await open(page, 'screen.html?s=s3&state=confirm-patient&theme=light&device=tablet', devices.tablet);
  const dialog = page.getByRole('dialog', { name: /confirm patient/i });
  await expect(dialog).toBeVisible();
  for (const field of ['token', 'name', 'age', 'sex']) {
    await expect(dialog.locator(`[data-identity=${field}]`)).not.toBeEmpty();
  }
  await expect(dialog.getByRole('button', { name: /save triage/i })).toBeVisible();
});
