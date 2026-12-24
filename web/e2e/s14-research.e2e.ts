import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { openResearch, query } from './research-data';

/** S14 (ADR 0033): from a number to a record, a question, an answer and a closed query. Made-up counts, no patient. */

const noSeriousIssue = async (page: Page) => {
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
    // The top bar's person button, excused in a11y.e2e.ts: its name says more than the initials on it.
    .exclude('[data-testid="person"]')
    .analyze();
  const serious = violations.filter((v) => v.impact === 'serious' || v.impact === 'critical');
  expect(serious.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`)).toEqual([]);
};

for (const theme of ['light', 'dark'] as const) {
  test(`both screens pass axe, ${theme}`, async ({ page, browser }) => {
    const dark = (p: Page) =>
      p.evaluate((on) => document.documentElement.classList.toggle('dark', on), theme === 'dark');
    await openResearch(
      page,
      'Analyst',
      query(1, { status: 'answered', answer: 'corrected', newValue: '97' }),
      query(2),
      query(3, { status: 'closed', answer: 'not_available', closedAt: '2026-10-21T05:00:00Z' }),
    );
    await dark(page);
    await page.getByRole('button', { name: /24 records, Entered over 60 min late, S03/ }).click();
    await page
      .getByRole('button', { name: /^Ask the site/ })
      .first()
      .click();
    await noSeriousIssue(page);
    await page.getByRole('button', { name: /^Queries/ }).click();
    await noSeriousIssue(page);

    const desk = await (await browser.newContext()).newPage();
    await openResearch(
      desk,
      'DEO',
      query(1),
      query(2, { status: 'answered', answer: 'not_available' }),
    );
    await dark(desk);
    await desk.getByRole('button', { name: /^Answer for token/ }).click();
    await noSeriousIssue(desk);
    await desk.context().close();
  });
}

test('the analyst goes from a number to a question, and to a closed query', async ({ page }) => {
  const server = await openResearch(page, 'Analyst');
  const cell = page.getByRole('button', { name: '7 records, SpO₂ outside 0–100 %, S03' });
  await cell.click();
  const records = page.locator('[data-records]');
  await expect(records.getByRole('heading')).toHaveText('SpO₂ outside 0–100 % · S03');
  await expect(records.getByRole('listitem')).toHaveCount(7);
  await expect(records.getByRole('listitem').first()).toContainText('970 %');

  await records
    .getByRole('button', { name: /^Ask the site/ })
    .first()
    .click();
  await expect(records.getByLabel('Question to the site')).toHaveValue(/not possible/);
  await records.getByRole('button', { name: 'Send question' }).click();
  await expect(
    page.getByRole('status').filter({ hasText: 'Question sent to the site.' }),
  ).toBeVisible();
  // Asked once: the record says so and offers no second question.
  await expect(records.getByRole('listitem').first()).toContainText('Asked');
  await expect(records.getByRole('button', { name: /^Ask the site/ })).toHaveCount(6);

  // The site answers; the analyst doubts it once, then accepts.
  const answered = () => {
    server.queries = server.queries.map((q) => ({
      ...q,
      siteId: '00000000-0000-7000-8000-000000000003',
      status: 'answered',
      answer: 'corrected',
      newValue: '97',
    }));
  };
  answered();
  await page.getByRole('button', { name: 'Refresh' }).click();
  await page.getByRole('button', { name: /^Queries 1 to review/ }).click();
  await page.getByRole('button', { name: 'Send back' }).click();
  await page.getByLabel('New question to the site').fill('Is it 97 or 79?');
  await page.getByRole('button', { name: 'Send back' }).click();
  await expect(page.getByText('With the site')).toBeVisible();
  expect(server.queries[0]).toMatchObject({
    status: 'open',
    question: 'Is it 97 or 79?',
    answer: null,
  });

  answered();
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.locator('[data-query]')).toContainText('970 %→ 97 %');
  await page.getByRole('button', { name: 'Accept' }).click();
  await expect(page.locator('[data-query]')).toContainText('Closed');
  await page.getByRole('button', { name: 'Checks' }).click();
  await expect(
    page.getByRole('button', { name: '6 records, SpO₂ outside 0–100 %, S03' }),
  ).toBeVisible();
});

test('a question about a paper form leads the desk to the form by its number and day', async ({
  page,
}) => {
  const paper = { oldValue: null, researchId: '5f0c1d21-7a11-4c55-9d10-3a2b4c5d6e7f' };
  const server = await openResearch(
    page,
    'DEO',
    query(1, { ...paper, check: 'arrival_time_missing', field: 'arrived_at', question: 'When?' }),
    query(2, { ...paper, check: 'paper_entries_differ', field: 'paper_form', question: 'Settle?' }),
  );
  const [time, differ] = [0, 1].map((i) => page.locator('[data-query]').nth(i));
  await expect(time).toContainText('Form B-117');
  await expect(time).toContainText('3 Aug 2026, no time');
  await differ.getByRole('button', { name: 'Answer for Form B-117' }).click();
  // Nothing to type: the form is settled on its own screen.
  await expect(differ.getByRole('radio')).toHaveCount(1);
  await differ.getByRole('radio', { name: /^Settled now/ }).check();
  await differ.getByRole('button', { name: 'Send answer' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'Answer sent.' })).toBeVisible();
  expect(server.queries[1]).toMatchObject({ status: 'answered', answer: 'confirmed' });
});

test('the desk answers with the keyboard only, and the focus is never lost', async ({ page }) => {
  const server = await openResearch(page, 'DEO', query(1), query(2));
  const [first, next] = [
    page.getByRole('button', { name: 'Answer for token 062' }),
    page.getByRole('button', { name: 'Answer for token 063' }),
  ];
  await first.focus();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('radio', { name: 'The right SpO₂ is' })).toBeFocused();
  await expect(page.getByRole('button', { name: 'Send answer' })).toBeDisabled();

  // Cancel, the last button, gives the focus back to the button that opened the form.
  await page.getByRole('button', { name: 'Cancel' }).focus();
  await page.keyboard.press('Enter');
  await expect(first).toBeFocused();

  await page.keyboard.press('Enter');
  await expect(page.getByRole('radio', { name: 'The right SpO₂ is' })).toBeFocused();
  await page.keyboard.press('Tab');
  await page.keyboard.type('97');
  await expect(page.getByRole('radio', { name: 'The right SpO₂ is' })).toBeChecked();
  await page.keyboard.press('Enter');
  await expect(page.getByRole('status').filter({ hasText: 'Answer sent.' })).toBeVisible();
  await expect(page.getByRole('region', { name: 'Waiting for the study team' })).toContainText(
    '97 %',
  );
  // One question is left (the list numbers its tokens again).
  await expect(next).toBeFocused();
  expect(server.queries[0]).toMatchObject({
    status: 'answered',
    answer: 'corrected',
    newValue: '97',
  });
});

test('the desk is asked before a half-filled registration is lost', async ({ page }) => {
  await openResearch(page, 'DEO', query(1));
  await page.getByRole('link', { name: 'Register' }).click();
  await page.keyboard.press('F2');
  const name = page.getByLabel('Name', { exact: true });
  await name.fill('Synthetic Kiran');
  page.once('dialog', (d) => void d.dismiss());
  await page.getByRole('link', { name: 'Data queries' }).click();
  await expect(name).toHaveValue('Synthetic Kiran');
  page.once('dialog', (d) => void d.accept());
  await page.getByRole('link', { name: 'Data queries' }).click();
  await expect(page.getByRole('heading', { level: 1, name: 'Data queries' })).toBeVisible();
});

test('a refresh that fails on the server is not called up to date', async ({ page }) => {
  const server = await openResearch(page, 'Analyst');
  server.api.answers.set('POST /research/copy/refresh', () => ({
    status: 200,
    body: {
      refreshedAt: '2026-10-24T20:30:00Z',
      reason: 'manual',
      rows: 1,
      refreshing: false,
      sites: [],
    },
  }));
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.getByRole('alert')).toContainText('The refresh did not finish');
  await expect(page.getByText('The study data is up to date.')).toHaveCount(0);
});

test('a refresh keeps the question that is being written', async ({ page }) => {
  await openResearch(page, 'Analyst');
  await page.getByRole('button', { name: '7 records, SpO₂ outside 0–100 %, S03' }).click();
  await page
    .getByRole('button', { name: /^Ask the site/ })
    .first()
    .click();
  const text = page.getByLabel('Question to the site');
  await expect(text).toBeFocused();
  await text.fill('Is it 97?');
  await page.getByRole('button', { name: 'Refresh' }).click();
  await expect(page.getByRole('status').filter({ hasText: 'up to date' })).toBeVisible();
  await expect(text).toHaveValue('Is it 97?');
});

test("a time answer is sent as Indian time; a refusal is shown in the server's words", async ({
  page,
}) => {
  const late = query(1, {
    check: 'late_entry',
    field: 'received_at',
    oldValue: '185 min',
    question: 'Is the triage time right?',
  });
  const server = await openResearch(page, 'DEO', late);
  await expect(page.locator('[data-query]')).toContainText('Saved triage time: 18 Oct, 10:20');
  await page.getByRole('button', { name: 'Answer for token 062' }).click();
  await page.getByRole('radio', { name: 'The right triage time is' }).check();
  await page.locator('input[type="datetime-local"]').fill('2026-10-18T10:20');
  server.api.answers.set(`POST /research/site-queries/${late.id}/answer`, () => ({
    status: 409,
    body: { code: 'not_open', title: 'Someone has already answered this query' },
  }));
  await page.getByRole('button', { name: 'Send answer' }).click();
  await expect(page.getByRole('alert')).toContainText('Someone has already answered this query');
  const [sent] = server.api.sent('POST', `/research/site-queries/${late.id}/answer`);
  expect(sent.body).toEqual({ answer: 'corrected', value: '2026-10-18T10:20:00+05:30' });
});

test('a server without research data says so', async ({ page }) => {
  const server = await openResearch(page, 'Analyst');
  server.api.answers.set('GET /research/quality', () => ({
    status: 503,
    body: { code: 'not_available', title: 'Research data is not available on this server.' },
  }));
  await page.reload();
  await expect(page.getByRole('alert')).toContainText(
    'Research data is not available on this server.',
  );
});

test('review screenshots', async ({ page }) => {
  const dir = process.env['SHOTS_DIR'];
  test.skip(
    !process.env['SCREENSHOTS'] || !dir || test.info().project.name !== 'desk',
    'SCREENSHOTS=1 SHOTS_DIR=<folder>, desk project only',
  );
  const rows = [
    query(1, {
      status: 'answered',
      answer: 'corrected',
      newValue: '97',
      answeredAt: '2026-10-21T05:00:00Z',
    }),
    query(2, {
      answeredAt: '2026-10-22T05:00:00Z',
      status: 'answered',
      check: 'duplicate_registration',
      field: 'arrived_at',
      oldValue: null,
      answer: 'duplicate',
      question: 'This person was registered twice within 30 minutes. Is it the same visit?',
      siteId: '00000000-0000-7000-8000-000000000001',
    }),
    query(3, {
      check: 'late_entry',
      field: 'received_at',
      oldValue: '185 min',
      question: 'This triage was entered late. Is the triage time right?',
    }),
    query(4, {
      status: 'closed',
      check: 'phone_reason_missing',
      field: 'phone_reason',
      oldValue: null,
      answer: 'corrected',
      newValue: 'unconscious',
      question: 'No phone number and no reason are saved. Why was there no number?',
      closedAt: '2026-10-21T05:00:00Z',
    }),
  ];
  for (const role of ['Analyst', 'DEO'] as const) {
    const p = await page.context().newPage();
    await p.context().clearCookies();
    await p.setViewportSize(
      role === 'DEO' ? { width: 1366, height: 768 } : { width: 1440, height: 900 },
    );
    await openResearch(p, role, ...rows);
    for (const theme of ['light', 'dark']) {
      await p.evaluate(
        (d) => document.documentElement.classList.toggle('dark', d),
        theme === 'dark',
      );
      const shot = (name: string) =>
        p.screenshot({ path: `${dir}/s14-${role}-${name}-${theme}.png` });
      if (role === 'DEO') {
        await p
          .getByRole('button', { name: /^Answer for token/ })
          .first()
          .click();
        await shot('answer');
        await p.getByRole('button', { name: 'Cancel' }).click();
        continue;
      }
      await p.getByRole('button', { name: /^Checks/ }).click();
      await p.getByRole('button', { name: /24 records, Entered over/ }).click();
      await p
        .getByRole('button', { name: /^Ask the site/ })
        .first()
        .click();
      await shot('checks');
      await p.getByRole('button', { name: /^Queries/ }).click();
      await shot('queries');
    }
    await p.close();
  }
});
