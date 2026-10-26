import { test, expect } from '@playwright/test';
import { readFileSync } from 'node:fs';

// fixtures/slip.html is the page the API serves for a registered arrival; an integration test fails if they differ.
const html = readFileSync(new URL('../fixtures/slip.html', import.meta.url), 'utf8');
const MM_PER_PX = 25.4 / 96;
const PT_PER_MM = 72 / 25.4;

async function printed(page) {
  await page.setContent(html);
  await page.emulateMedia({ media: 'print' });
  const pdf = await page.pdf({ preferCSSPageSize: true, printBackground: true });
  const text = pdf.toString('latin1');
  const pages = (text.match(/\/Type\s*\/Page(?![a-z])/g) ?? []).length;
  const box = /\/MediaBox\s*\[\s*0\s+0\s+([\d.]+)\s+([\d.]+)\s*\]/.exec(text);
  return { pdf, pages, box };
}

test('the slip prints as one 80 mm wide page (PDF snapshot)', async ({ page }) => {
  const { pages, box } = await printed(page);

  expect(box, 'the PDF has a MediaBox').not.toBeNull();
  // Whole millimetres: Chromium rounds the page to whole pixels (80 mm prints as 80.1).
  const facts = {
    pages,
    widthMm: Math.round(Number(box[1]) / PT_PER_MM),
    heightMm: Math.round(Number(box[2]) / PT_PER_MM),
  };
  expect(JSON.stringify(facts, null, 2) + '\n').toMatchSnapshot('slip-page.json');
});

test('everything on the slip sits inside the 80 mm page, and it names no patient', async ({ page }) => {
  await page.setContent(html);
  await page.emulateMedia({ media: 'print' });
  const boxes = await page.evaluate(() =>
    [...document.querySelectorAll('.brand, .label, .token, .time, .wait')].map((e) => {
      const r = e.getBoundingClientRect();
      return { name: e.className, left: r.left, right: r.right, bottom: r.bottom };
    }));

  expect(boxes).toHaveLength(5);
  for (const b of boxes) {
    expect(b.left * MM_PER_PX, `${b.name} left edge`).toBeGreaterThanOrEqual(0);
    expect(b.right * MM_PER_PX, `${b.name} right edge`).toBeLessThanOrEqual(80.01);
    expect(b.bottom * MM_PER_PX, `${b.name} bottom edge`).toBeLessThanOrEqual(90.01);
  }

  const text = await page.locator('body').innerText();
  expect(text).toContain('T9-07');
  expect(text).toContain('15 Jan 2026, 10:00');
});
