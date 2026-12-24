import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { readFileSync } from 'node:fs';
import { join } from 'node:path';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';

/** S21: the committed results of the analysis, as the API gives them out. */
const file = (name: string) =>
  JSON.parse(readFileSync(join(__dirname, '../../analysis/results', name), 'utf8'));
const FREEZE = { id: '0193f0a0-0000-7000-8000-000000000311', number: 2, label: 'Final analysis' };

async function openResults(page: Page, role: string, freeze: typeof FREEZE | null = FREEZE) {
  const api = new FakeApi({ ...sessionFor(role), deviceKind: 'laptop' });
  api.answers.set('GET /research/results', () => ({
    status: 200,
    body: { results: file('results.json'), method: file('method.json'), freeze },
  }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Study results' }).click();
  await page.getByRole('heading', { level: 1, name: 'Study results' }).waitFor();
  return api;
}

test('the investigator reads the answer, its checks and its limits', async ({ page }) => {
  await openResults(page, 'PI');
  await expect(page.getByRole('note')).toContainText('Demonstration on demo data.');
  const main = page.getByRole('region', { name: /^Triage came 56.5% sooner/ });
  await expect(main).toContainText('22.8 min');
  await expect(main).toContainText('9.9 min');
  const checks = page.getByRole('region', { name: 'Does the result depend on one choice?' });
  await expect(checks.getByRole('row')).toHaveCount(9);
  await expect(checks.getByRole('row', { name: /Permutation test/ })).toContainText('0.0002');
  await expect(
    page.getByRole('region', { name: 'By hospital and period' }).locator('tbody td'),
  ).toHaveCount(56);
  const other = page.getByRole('region', { name: 'Other outcomes' });
  await expect(other.getByRole('row', { name: /Left without being seen/ })).toContainText(
    'Under 5',
  );
  await expect(other.getByRole('row', { name: /Re-triage on time/ })).toContainText(
    'Not available',
  );
  await expect(page.getByRole('link', { name: 'Download the study report' })).toHaveAttribute(
    'href',
    '/api/v1/research/results/report',
  );
  // The investigator has no freezes screen: the freeze is named, not linked.
  await expect(page.getByText('Data freeze 2: Final analysis.')).toBeVisible();
  await expect(page.getByRole('link', { name: /Data freeze 2/ })).toHaveCount(0);
});

test('the biostatistician goes from the results to their data freeze', async ({ page }) => {
  await openResults(page, 'Biostatistician');
  await page.getByRole('link', { name: 'Data freeze 2: Final analysis' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Data freezes' })).toBeVisible();
});

test('without the same freeze here the screen says so, and a failed load can be tried again', async ({
  page,
}) => {
  const api = await openResults(page, 'Analyst', null);
  await expect(
    page.getByText('This system has no data freeze with the same visits.'),
  ).toBeVisible();
  const good = api.answers.get('GET /research/results')!;
  api.answers.set('GET /research/results', () => ({ status: 500, body: {} }));
  await page.getByRole('link', { name: 'Overview' }).click();
  await page.getByRole('link', { name: 'Study results' }).click();
  await expect(page.getByRole('alert')).toBeVisible();
  api.answers.set('GET /research/results', good);
  await page.getByRole('button', { name: 'Try again' }).click();
  await expect(page.getByRole('note')).toBeVisible();
});

for (const [name, width, height] of [
  ['laptop', 1440, 900],
  ['phone', 390, 844],
] as const)
  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility fault and nothing scrolls sideways but the tables: ${name}, ${colorScheme}`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height });
      await openResults(page, 'Biostatistician');
      await page.getByText('The patients in each group').click();
      await page.evaluate((t) => (document.documentElement.dataset['theme'] = t), colorScheme);
      const { violations } = await new AxeBuilder({ page }).include('th-results-screen').analyze();
      expect(violations.map((v) => `${v.id}: ${v.nodes[0].html}`)).toEqual([]);
      expect(
        await page.locator('th-results-screen').evaluate((e) => e.scrollWidth - e.clientWidth),
      ).toBeLessThanOrEqual(0);
      if (process.env['SHOTS']) {
        const h = await page.locator('th-results-screen').evaluate((e) => e.scrollHeight + 200);
        await page.setViewportSize({ width, height: h });
        await page.screenshot({ path: `${process.env['SHOTS']}/${name}-${colorScheme}.png` });
      }
    });
