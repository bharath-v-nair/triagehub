import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { readFile } from 'node:fs/promises';
import { openResearch, query } from './research-data';

/** S15 (ADR 0033): lock the study data, see its files, download one, and find it in the log. Made-up numbers. */

const FILES = [
  ['visits.csv', 6512, 2_113_900],
  ['data-queries.csv', 41, 6_240],
  ['data-dictionary.csv', 31, 3_310],
  ['README.txt', null, 2_020],
  ['manifest.json', null, 1_050],
] as const;

interface Freeze {
  id: string;
  number: number;
  label: string;
  cutoff: string;
  replaces: number | null;
}

const freeze = (number: number, label: string, cutoff: string, replaces: number | null = null) => ({
  id: `0193f0a0-0000-7000-8000-0000000003${10 + number}`,
  number,
  label,
  cutoff,
  visits: 6512,
  openQueries: 3,
  replaces,
  createdAt: '2026-10-25T05:00:00Z',
  files: FILES.map(([name, rows, bytes], i) => ({
    name,
    rows,
    bytes,
    sha256:
      `${number}${i}9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f0`.slice(0, 62) +
      'a8',
  })),
});

async function openFreezes(page: Page, ...made: ReturnType<typeof freeze>[]) {
  const server = await openResearch(page, 'Analyst', query(1), query(2, { status: 'closed' }));
  const { answers } = server.api;
  let list = made;
  const log: { at: string; freeze: number; file: string; person: string }[] = [];
  const serve = (f: Freeze) => {
    for (const [name] of FILES)
      answers.set(`GET /research/freezes/${f.id}/files/${name}`, () => {
        log.unshift({
          at: '2026-10-25T05:30:00Z',
          freeze: f.number,
          file: name,
          person: 'Test Analyst',
        });
        return { status: 200, body: { frozen: f.number } };
      });
  };
  made.forEach(serve);
  answers.set('GET /research/copy', () => ({
    status: 200,
    body: {
      refreshedAt: '2026-10-24T20:30:00Z',
      reason: 'nightly',
      rows: 6638,
      refreshing: false,
      sites: [],
    },
  }));
  answers.set('GET /research/freezes', () => ({ status: 200, body: { freezes: list } }));
  answers.set('GET /research/downloads', () => ({ status: 200, body: { downloads: log } }));
  answers.set('POST /research/freezes', (req) => {
    const body = req.postDataJSON() as { label: string; cutoff: string; replaces: string | null };
    const old = list.find((f) => f.id === body.replaces)?.number ?? null;
    const next = freeze(list.length + 1, body.label, body.cutoff, old);
    serve(next);
    list = [next, ...list];
    return { status: 201, body: { id: next.id, number: next.number } };
  });
  await page.getByRole('link', { name: 'Data freezes' }).click();
  await page.getByRole('heading', { level: 1, name: 'Data freezes' }).waitFor();
  return server;
}

test('the analyst locks the data, downloads a file and sees it in the log', async ({ page }) => {
  const server = await openFreezes(page, freeze(1, 'Interim look', '2026-10-10'));
  await page.getByRole('button', { name: 'New freeze' }).click();
  const name = page.getByLabel('Name');
  await expect(name).toBeFocused();
  // 25 October 02:00 in India: the 24th is the last day that is over.
  await expect(page.getByLabel('Last day of arrivals')).toHaveValue('2026-10-24');
  await expect(page.getByText('1 data query is not closed (all days).')).toBeVisible();
  await expect(page.getByRole('button', { name: 'Lock the data' })).toBeDisabled();
  await name.fill('Final analysis');
  await page.getByLabel('Replaces').selectOption({ label: '1 · Interim look' });
  await page.getByRole('button', { name: 'Lock the data' }).click();

  await expect(page.getByRole('status').filter({ hasText: 'Freeze 2 is locked.' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'New freeze' })).toBeFocused();
  expect(server.api.sent('POST', '/research/freezes')[0].body).toMatchObject({
    label: 'Final analysis',
    cutoff: '2026-10-24',
  });
  await expect(page.locator('[data-freeze="1"]')).toContainText('Replaced by 2');

  const file = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Download visits.csv of freeze 2' }).click();
  const saved = await file;
  expect(saved.suggestedFilename()).toBe('triagehub-freeze-2-visits.csv');
  expect(await readFile(await saved.path(), 'utf8')).toBe('{"frozen":2}');
  await expect(page.getByRole('region', { name: 'Downloads' })).toContainText(
    'visits.csv of freeze 2',
  );
});

test('a lost answer shows the freeze that was made, before a second try', async ({ page }) => {
  const server = await openFreezes(page);
  const made = freeze(1, 'Final', '2026-10-24');
  server.api.answers.set('POST /research/freezes', () => {
    server.api.answers.set('GET /research/freezes', () => ({
      status: 200,
      body: { freezes: [made] },
    }));
    return { status: 500, body: { code: 'error', title: 'error' } };
  });
  await page.getByRole('button', { name: 'New freeze' }).click();
  await page.getByLabel('Name').fill('Final');
  await page.getByRole('button', { name: 'Lock the data' }).click();
  await expect(page.getByRole('alert')).toContainText('The server did not answer');
  await expect(page.locator('[data-freeze="1"]')).toContainText('Final');
  await expect(page.getByLabel('Name')).toBeFocused();
});

test('a long freeze is reported when it is in the list', async ({ page }) => {
  const server = await openFreezes(page);
  server.api.answers.set('POST /research/freezes', () => {
    server.api.answers.set('GET /research/freezes', () => ({
      status: 200,
      body: { freezes: [freeze(1, 'Final', '2026-10-24')] },
    }));
    return { status: 202 };
  });
  await page.getByRole('button', { name: 'New freeze' }).click();
  await page.getByLabel('Name').fill('Final');
  await page.getByRole('button', { name: 'Lock the data' }).click();
  await expect(page.getByRole('button', { name: 'Locking…' })).toBeVisible();
  await expect(page.getByRole('status').filter({ hasText: 'Freeze 1 is locked.' })).toBeVisible();
});

test('a file that no longer matches its hash is refused in words', async ({ page }) => {
  const one = freeze(1, 'Interim look', '2026-10-10');
  const server = await openFreezes(page, one);
  server.api.answers.set(`GET /research/freezes/${one.id}/files/visits.csv`, () => ({
    status: 500,
    body: {
      code: 'file_changed',
      title: 'This file no longer matches its SHA-256. Do not use this freeze.',
    },
  }));
  await page.getByRole('button', { name: 'Download visits.csv of freeze 1' }).click();
  await expect(page.getByRole('alert')).toContainText('no longer matches its SHA-256');
});

for (const theme of ['light', 'dark'] as const) {
  test(`passes axe, ${theme}`, async ({ page }) => {
    await openFreezes(
      page,
      freeze(2, 'Final', '2026-10-20', 1),
      freeze(1, 'Interim', '2026-10-10'),
    );
    await page.evaluate(
      (d) => document.documentElement.classList.toggle('dark', d),
      theme === 'dark',
    );
    await page.getByRole('button', { name: 'New freeze' }).click();
    await page.getByLabel('Name').fill('Next');
    const { violations } = await new AxeBuilder({ page })
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .exclude('[data-testid="person"]')
      .analyze();
    const serious = violations.filter((v) => v.impact === 'serious' || v.impact === 'critical');
    expect(serious.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`)).toEqual([]);
    const dir = process.env['SHOTS_DIR'];
    if (dir && test.info().project.name === 'desk') {
      await page.getByRole('button', { name: 'Download visits.csv of freeze 2' }).click();
      await page.getByRole('region', { name: 'Downloads' }).waitFor();
      await page.setViewportSize({ width: 1440, height: 900 });
      await page.screenshot({ path: `${dir}/s15-${theme}.png` });
    }
  });
}
