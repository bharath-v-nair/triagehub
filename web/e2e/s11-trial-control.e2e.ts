import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

/** S11 trial control (ADR 0034): the locked plan has no edit, and a change waits for a second person. */
const ids = Array.from({ length: 7 }, (_, i) => `01930000-0000-7000-8000-00000000000${i + 1}`);
const LOCKED = ['07-31', '08-30', '09-29', '10-29', '11-28', '12-28'].map((d) => `2026-${d}`);
LOCKED.push('2027-01-27');

function control() {
  const sites = ids.map((siteId, i) => ({
    siteId,
    code: `S0${i + 1}`,
    name: `Trial site S0${i + 1}`,
    lockedPlan: LOCKED[i],
    planNow: LOCKED[i],
    switchedOn: i > 3 ? null : i === 1 ? '2026-09-01' : LOCKED[i],
    state: i > 4 ? 'control' : i === 4 ? 'due' : 'triagehub',
    daysFromPlan: i === 1 ? 2 : i === 4 ? 12 : 0,
  }));
  const change = (o: Record<string, unknown>) => ({
    id: crypto.randomUUID(),
    kind: 'actual',
    fromDate: null,
    reason: 'as_planned',
    note: null,
    requestedBy: 'Coordinator central',
    requestedAt: '2026-09-01T12:30:00Z',
    status: 'approved',
    decidedBy: 'PI central',
    decidedAt: '2026-09-01T13:30:00Z',
    mine: true,
    ...o,
  });
  const undecided = { status: 'pending', decidedBy: null, decidedAt: null };
  return {
    today: '2026-12-10',
    canChange: true,
    sites,
    changes: [
      change({
        ...undecided,
        siteId: ids[6],
        kind: 'plan',
        fromDate: LOCKED[6],
        toDate: '2027-02-03',
        reason: 'other',
        note: 'The new ED block opens a week later.',
        requestedBy: 'PI central',
        requestedAt: '2026-12-09T05:30:00Z',
        mine: false,
      }),
      change({ siteId: ids[1], toDate: '2026-09-01', reason: 'training_incomplete' }),
      change({ siteId: ids[0], toDate: LOCKED[0] }),
    ],
  };
}

async function open(page: Page, role = 'Coordinator', patch: Record<string, unknown> = {}) {
  const api = new FakeApi({ ...sessionFor(role, `Test ${role}`), deviceKind: 'laptop' });
  const state = { ...control(), ...patch };
  api.answers.set('GET /trial/control', () => ({ status: 200, body: state }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Trial control' }).click();
  await page.getByRole('heading', { name: 'Switch dates' }).waitFor();
  return { api, state };
}

const axe = async (page: Page) =>
  (
    await new AxeBuilder({ page })
      .include('th-control-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze()
  ).violations.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`);

const row = (page: Page, code: string) => page.locator(`tr[data-site="${code}"]`);

test('locked plan, actual switch and a switch nobody recorded are three different things', async ({
  page,
}) => {
  await open(page);
  await expect(page.getByRole('heading', { name: '4 of 7 sites have switched' })).toBeVisible();
  await expect(row(page, 'S02')).toContainText('2 days after the locked plan');
  await expect(row(page, 'S05')).toContainText('Switch due');
  await expect(row(page, 'S05')).toContainText('12 days past the planned day, not recorded');
  await expect(row(page, 'S05').getByRole('cell').last()).toBeVisible();
  expect(await smallText(page.locator('th-control-screen'))).toEqual([]);
  expect(await axe(page)).toEqual([]);
  await page.evaluate(() => document.documentElement.classList.add('dark'));
  expect(await axe(page)).toEqual([]);
  const over = await page.evaluate(() => document.documentElement.scrollWidth - window.innerWidth);
  expect(over).toBeLessThanOrEqual(0);
});

test('a second person approves: the change moves from the queue to the history', async ({
  page,
}) => {
  const { api, state } = await open(page);
  const queue = page.locator('[data-pending]');
  await expect(queue).toContainText('Move the planned switch from 27 Jan 2027 to 3 Feb 2027');
  await expect(queue).toContainText('The new ED block opens a week later.');
  const id = state.changes[0].id;
  api.answers.set(`POST /trial/changes/${id}/decision`, () => {
    Object.assign(state.changes[0], {
      status: 'approved',
      decidedBy: 'Test Coordinator',
      decidedAt: '2026-12-10T08:00:00Z',
    });
    Object.assign(state.sites[6], { planNow: '2027-02-03', daysFromPlan: 7 });
    return { status: 200, body: { id, status: 'approved' } };
  });
  await page.getByRole('button', { name: 'Approve the change for S07' }).click();
  await expect(page.getByText('S07: change approved.')).toBeVisible();
  await expect(queue).toHaveCount(0);
  await expect(row(page, 'S07')).toContainText('7 days after the locked plan');
  await expect(row(page, 'S07')).toContainText('27 Jan 2027'); // the locked plan stays on show
  expect(api.sent('POST', `/trial/changes/${id}/decision`)[0].body).toEqual({
    decision: 'approve',
  });
});

test('recording a switch by keyboard sends a request, and the site does not change yet', async ({
  page,
}) => {
  const { api } = await open(page);
  api.answers.set('POST /trial/changes', () => ({
    status: 201,
    body: { id: crypto.randomUUID(), status: 'pending' },
  }));
  await page.getByRole('button', { name: 'Record switch of S05' }).press('Enter');
  await expect(page.getByRole('heading', { name: 'Change S05' })).toBeFocused();
  await expect(page.getByRole('radio', { name: 'The site has switched' })).toBeChecked();
  const send = page.getByRole('button', { name: 'Send for approval' });
  await send.press('Enter');
  expect(api.sent('POST', '/trial/changes')).toHaveLength(0);
  await page.getByLabel('Date of the switch').fill('2026-12-11');
  await expect(page.getByText('A switch that happened is dated today or earlier.')).toBeVisible();
  await page.getByLabel('Date of the switch').fill('2026-12-01');
  await page.getByLabel('Reason').selectOption({ label: 'Technical problem' });
  expect(await axe(page)).toEqual([]);
  await send.press('Enter');
  await expect(page.getByText('Nothing changes until a second person approves it.')).toBeVisible();
  await expect(row(page, 'S05')).toContainText('Switch due');
  expect(api.sent('POST', '/trial/changes')[0].body).toEqual({
    siteId: ids[4],
    kind: 'actual',
    date: '2026-12-01',
    reason: 'technical_problem',
    note: null,
  });
});

test('your own change can only be withdrawn, and a refusal is said in words', async ({ page }) => {
  const { api, state } = await open(page);
  state.changes[0].mine = true;
  await page.reload();
  await expect(page.getByText('Another person decides')).toBeVisible();
  await expect(page.getByRole('button', { name: /Approve/ })).toHaveCount(0);
  api.answers.set(`POST /trial/changes/${state.changes[0].id}/decision`, () => ({
    status: 409,
    body: { code: 'already_decided', title: 'This change was already decided', status: 409 },
  }));
  await page.getByRole('button', { name: 'Withdraw the change for S07' }).click();
  await expect(page.getByText('This change was already decided.')).toBeVisible();
});

test('a biostatistician reads the schedule and has nothing to press', async ({ page }) => {
  await open(page, 'Biostatistician', { canChange: false });
  await expect(page.locator('th-control-screen').getByRole('button')).toHaveCount(0);
});

test('screenshots for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  await open(page);
  await page.getByRole('button', { name: 'Change S06' }).click();
  for (const theme of ['light', 'dark']) {
    await page.evaluate(
      (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
      theme,
    );
    await page.screenshot({
      path: `${process.env['SHOTS']}/s11-${theme}-${page.viewportSize()!.width}.png`,
      fullPage: true,
    });
  }
});
