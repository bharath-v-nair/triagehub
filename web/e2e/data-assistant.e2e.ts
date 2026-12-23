import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { QUESTION, SQL, askQuestion, draft, openData, ran } from './data-fixtures';
import { FakeApi, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

const axe = async (page: Page) =>
  (
    await new AxeBuilder({ page })
      .include('th-data-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze()
  ).violations.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`);

test.describe('Ask the pilot data (ADR 0032)', () => {
  for (const [role, device] of [
    ['Admin', 'laptop'],
    ['Doctor', 'tablet'],
  ] as const) {
    test(`${role}: the SQL is read and approved before anything runs`, async ({ page }) => {
      const api = await openData(page, role, device);
      await expect(page.getByText('Simulated pilot data')).toBeVisible();
      await askQuestion(page);

      await expect(page.getByRole('region', { name: 'SQL' })).toHaveText(SQL);
      await expect(page.getByText('Not run yet')).toBeVisible();
      await expect(page.getByRole('table')).toHaveCount(0);
      expect(api.sent('POST', '/ai/data/ask').map((r) => r.body)).toEqual([{ question: QUESTION }]);
      expect(api.sent('POST', '/ai/data/run')).toHaveLength(0);

      await page.getByRole('button', { name: 'Run this query' }).click();
      await expect(page.getByRole('row')).toHaveCount(10);
      // The result opens below the fold on a laptop, so the screen brings it into view.
      await expect(page.getByRole('columnheader', { name: 'patients' })).toBeInViewport();
      await expect(page.getByText('3 groups are left out')).toBeVisible();
      await expect(page.getByText('“<5” stands for a count from 1 to 4')).toBeVisible();
      await expect(page.getByText('Rows have no fixed order.')).toBeVisible();
      const [run] = api.sent('POST', '/ai/data/run');
      expect(Object.keys(run.body as object)).toEqual(['draftId']);

      expect(await smallText(page.locator('th-data-screen'))).toEqual([]);
      expect(await axe(page)).toEqual([]);
      await page.evaluate(() => document.documentElement.classList.add('dark'));
      expect(await axe(page)).toEqual([]);
    });
  }

  test('works by keyboard alone: ask, read, run, and focus never gets lost', async ({ page }) => {
    await openData(page);
    await page.getByLabel('Your question').focus();
    await page.keyboard.type(QUESTION);
    await page.keyboard.press('Tab');
    const send = page.getByRole('button', { name: 'Write the query' });
    await expect(send).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('status').filter({ hasText: 'It has not run' })).toHaveCount(1);
    await expect(send).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('region', { name: 'SQL' })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('button', { name: 'Run this query' })).toBeFocused();
    await page.keyboard.press('Enter');
    await expect(page.getByRole('button', { name: 'Run again' })).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(page.getByRole('region', { name: 'Result table' })).toBeFocused();
  });

  test('AI off: the server says so, and the weekly report still works', async ({ page }) => {
    const api = await openData(page);
    const off = 'The data assistant is off at this site. The weekly report still works.';
    api.answers.set('POST /ai/data/ask', () => ({
      status: 200,
      body: draft({ outcome: 'off', sql: null, explanation: null, message: off }),
    }));
    await askQuestion(page);
    await expect(page.locator('[data-message]')).toHaveText(off);
    await expect(page.getByRole('button', { name: 'Run this query' })).toHaveCount(0);
    expect(await axe(page)).toEqual([]);

    await page.getByLabel('Pilot week').selectOption('12');
    await page.getByRole('button', { name: 'Show report' }).click();
    await expect(page.getByRole('heading', { name: 'Week 12' })).toBeVisible();
    await expect(page.getByText('2,843')).toBeVisible();
    await expect(page.getByText('Fewer than 5')).toBeVisible();
    expect(await axe(page)).toEqual([]);
  });

  test('a server without the pilot data says so instead of showing the forms', async ({ page }) => {
    const api = await openData(page);
    const message =
      'Pilot data is not available on this server. The rest of TriageHub works as usual.';
    api.answers.set('GET /ai/data/status', () => ({
      status: 200,
      body: { available: false, message },
    }));
    await page.getByRole('link', { name: 'Board' }).click();
    await page.getByRole('link', { name: 'Pilot data' }).click();
    await expect(page.getByText(message)).toBeVisible();
    await expect(page.getByRole('button', { name: 'Write the query' })).toHaveCount(0);
    expect(await axe(page)).toEqual([]);
  });

  test('a wide, long result scrolls inside its panel, never the page sideways', async ({
    page,
  }) => {
    const api = await openData(page, 'Doctor', 'tablet');
    const columns = Array.from({ length: 14 }, (_, i) => `measure_number_${i + 1}`);
    api.answers.set('POST /ai/data/run', () => ({
      status: 200,
      body: ran({
        columns,
        rows: Array.from({ length: 200 }, (_, r) => columns.map((_, c) => r * 10 + c)),
        more: true,
      }),
    }));
    await askQuestion(page);
    await page.getByRole('button', { name: 'Run this query' }).click();
    await expect(page.getByText('The query found more than 200 rows')).toBeVisible();
    for (const width of [1440, 1280, 800]) {
      await page.setViewportSize({ width, height: 800 });
      const over = await page.evaluate(
        () => document.documentElement.scrollWidth - window.innerWidth,
      );
      expect(over, `${width}px`).toBeLessThanOrEqual(0);
      const box = await page
        .locator('th-data-screen')
        .evaluate((e) => e.scrollWidth - e.clientWidth);
      expect(box, `screen at ${width}px`).toBeLessThanOrEqual(0);
    }
  });

  test('a nurse has no link to it, and the address sends them home', async ({ page }) => {
    await new FakeApi(sessionFor('Nurse')).attach(page);
    await signIn(page);
    await expect(page.getByRole('link', { name: 'Board' })).toBeVisible();
    await expect(page.getByRole('link', { name: 'Pilot data' })).toHaveCount(0);
    await page.goto('/data');
    await expect(page).toHaveURL(/\/triage$/);
  });
});
