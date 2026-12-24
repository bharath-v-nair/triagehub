import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { collectConsole, fakeApiFor, signIn } from './fake-api';

const line = (what: string, ok: boolean, detail: string) => ({ what, ok, detail });
const NAMES = ['A', 'B', 'C', 'D', 'E', 'F', 'G'];

function site(i: number, over: Record<string, unknown> = {}, trained = true, checked = true) {
  const code = `S0${i + 1}`;
  return {
    siteId: `00000000-0000-7000-8000-00000000000${i + 1}`,
    code,
    name: `Demo Medical College ${NAMES[i]}`,
    planNow: `2027-0${i + 1}-10`,
    switchedOn: null,
    decision: null,
    facts: [
      {
        kind: 'people',
        ok: true,
        lines: [
          line('Registration operator', true, '2 active'),
          line('Triage nurse', true, '6 active'),
          line('ED doctor', true, '4 active'),
          line('Hospital manager', true, '1 active'),
        ],
      },
      {
        kind: 'devices',
        ok: true,
        lines: [
          line('Registration desk', true, '1 of 1 seen in the last 24 hours'),
          line('Triage tablet', true, '2 of 3 seen in the last 24 hours'),
          line('Doctor workstation', true, '1 of 1 seen in the last 24 hours'),
          line('Waiting-room screen', true, '1 of 1 seen in the last 24 hours'),
        ],
      },
      {
        kind: 'training',
        ok: trained,
        lines: [
          line('Nurse One', true, '6 of 6 practice patients passed'),
          line('Nurse Two', trained, `${trained ? 6 : 2} of 6 practice patients passed`),
        ],
      },
      {
        kind: 'network',
        ok: checked,
        lines: checked
          ? [line('Triage tablet 1', true, '95% answered within 120 ms, none lost')]
          : [],
      },
    ],
    ...over,
  };
}

async function readiness(page: Page, role: string) {
  const api = await fakeApiFor(page, role);
  const sites = [
    site(0, {
      switchedOn: '2026-12-01',
      decision: {
        ready: true,
        openFacts: [],
        note: null,
        by: 'Test Coordinator',
        at: '2026-11-28T06:00:00Z',
      },
    }),
    site(1),
    site(2, {}, false, false),
    ...[3, 4, 5, 6].map((i) => site(i, {}, false)),
  ];
  api.answers.set('GET /trial/readiness', () => ({
    status: 200,
    body: { canDecide: role !== 'PI', sites },
  }));
  await signIn(page);
  await page
    .getByRole('navigation', { name: 'Screens' })
    .getByRole('link', { name: 'Site readiness' })
    .click();
  await expect(
    page.getByRole('heading', { name: '1 of 6 hospitals still to switch have everything' }),
  ).toBeVisible();
  return { api, sites };
}

const card = (page: Page, code: string) => page.locator(`[data-site="${code}"]`);

const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({
        path: `docs/screenshots/s17-ready-${name}-${test.info().project.name}.png`,
        fullPage: true,
      })
    : Promise.resolve();

test.describe('S17 site readiness', () => {
  test('the next hospital to switch is on top, and a complete one is recorded in one step', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const { api, sites } = await readiness(page, 'FieldCoordinator');
    await expect(page.locator('[data-site]').first()).toHaveAttribute('data-site', 'S02');
    await expect(page.locator('[data-site]').last()).toHaveAttribute('data-site', 'S01');
    await shot(page, 'list');
    api.answers.set(`POST /trial/readiness/${sites[1].siteId}`, () => {
      sites[1] = site(1, {
        decision: {
          ready: true,
          openFacts: [],
          note: null,
          by: 'Test FieldCoordinator',
          at: new Date().toISOString(),
        },
      });
      return { status: 204 };
    });
    await page.getByRole('button', { name: 'Record S02 as ready' }).click();
    await expect(
      page.getByRole('status').filter({ hasText: 'S02: recorded as ready.' }),
    ).toBeVisible();
    await expect(card(page, 'S02')).toContainText('Recorded as ready by Test FieldCoordinator');
    expect(api.sent('POST', `/trial/readiness/${sites[1].siteId}`)[0].body).toEqual({
      ready: true,
      note: null,
    });
    expect(logs).toEqual([]);
  });

  test('an open hospital shows who is missing, and "ready" asks why', async ({ page }) => {
    const { api, sites } = await readiness(page, 'Coordinator');
    const s03 = card(page, 'S03');
    await expect(s03).toContainText('1 person still to train');
    await expect(s03).toContainText('No device to check yet');
    await s03.locator('[data-fact="training"] summary').click();
    await expect(s03.getByText('2 of 6 practice patients passed')).toBeVisible();
    await page.getByRole('button', { name: 'Record S03 as ready' }).click();
    const note = page.getByLabel(/Still open: training, network\. Why is S03 ready anyway\?/);
    await expect(note).toBeFocused();
    const save = s03.getByRole('button', { name: 'Record as ready', exact: true });
    await expect(save).toBeDisabled();
    await note.fill('Nurse Two finishes tomorrow');
    await shot(page, 'note');
    const axe = await new AxeBuilder({ page }).analyze();
    expect(axe.violations.map((v) => v.id)).toEqual([]);
    api.answers.set(`POST /trial/readiness/${sites[2].siteId}`, () => ({ status: 204 }));
    await save.click();
    await expect
      .poll(() => api.sent('POST', `/trial/readiness/${sites[2].siteId}`).map((r) => r.body))
      .toEqual([{ ready: true, note: 'Nurse Two finishes tomorrow' }]);
  });

  test('the principal investigator reads and records nothing', async ({ page }) => {
    await readiness(page, 'PI');
    await expect(page.getByRole('button', { name: /^Record/ })).toHaveCount(0);
  });
});
