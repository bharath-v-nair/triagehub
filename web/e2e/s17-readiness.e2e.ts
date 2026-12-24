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
    page.getByRole('heading', { name: '1 of 6 waiting hospitals has all four checks done' }),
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
    await page.getByRole('button', { name: 'Record as ready: S02' }).click();
    await expect(
      card(page, 'S02').getByRole('status').filter({ hasText: 'S02: recorded as ready.' }),
    ).toBeFocused();
    await expect(card(page, 'S02')).toContainText('Recorded as ready by Test FieldCoordinator');
    expect(api.sent('POST', `/trial/readiness/${sites[1].siteId}`)[0].body).toEqual({
      ready: true,
      note: null,
    });
    expect(logs.join('\n')).not.toMatch(/TypeError|NG0/);
  });

  test('an open hospital shows who is missing, and "ready" asks why', async ({ page }) => {
    const { api, sites } = await readiness(page, 'Coordinator');
    expect(api.sent('GET', '/trial/readiness')[0].headers['x-user-activity']).toBe('1');
    const s03 = card(page, 'S03');
    await expect(s03).toContainText('1 person still to train');
    await expect(s03).toContainText('No device to check yet');
    await s03.locator('[data-fact="training"] summary').click();
    await expect(s03.getByText('2 of 6 practice patients passed')).toBeVisible();
    await page.getByRole('button', { name: 'Record as ready: S03' }).click();
    const note = page.getByLabel(/Still open: training, network\. Why is S03 ready anyway\?/);
    await expect(note).toBeFocused();
    const save = s03.getByRole('button', { name: 'Record as ready', exact: true });
    await expect(save).toBeDisabled();
    await note.fill('Nurse Two finishes tomorrow');
    await shot(page, 'note');
    const axe = await new AxeBuilder({ page })
      .include('th-readiness-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze();
    expect(axe.violations.map((v) => v.id)).toEqual([]);
    api.answers.set(`POST /trial/readiness/${sites[2].siteId}`, () => ({ status: 204 }));
    await save.click();
    await expect
      .poll(() => api.sent('POST', `/trial/readiness/${sites[2].siteId}`).map((r) => r.body))
      .toEqual([{ ready: true, note: 'Nurse Two finishes tomorrow' }]);
  });

  test('a note typed for one hospital never reaches the record of another', async ({ page }) => {
    const { api, sites } = await readiness(page, 'Coordinator');
    await page.getByRole('button', { name: 'Record as ready: S03' }).click();
    await page.getByLabel(/Why is S03 ready anyway/).fill('Nurse Two finishes tomorrow');
    const post = (i: number) => `/trial/readiness/${sites[i].siteId}`;
    api.answers.set(`POST ${post(1)}`, () => ({ status: 204 }));
    // Once with the form of S03 still open, and once after Cancel.
    await page.getByRole('button', { name: 'Record as ready: S02' }).click();
    await expect.poll(() => api.sent('POST', post(1)).length).toBe(1);
    // What was typed for S03 is still there: recording S02 takes nothing away.
    await expect(page.getByLabel(/Why is S03 ready anyway/)).toHaveValue(
      'Nurse Two finishes tomorrow',
    );
    // Nor does opening the form of a third hospital.
    await page.getByRole('button', { name: 'Record as not ready: S04' }).click();
    await page.getByRole('button', { name: 'Record as ready: S03' }).click();
    await expect(page.getByLabel(/Why is S03 ready anyway/)).toHaveValue(
      'Nurse Two finishes tomorrow',
    );
    await card(page, 'S03').getByRole('button', { name: 'Cancel' }).click();
    await page.getByRole('button', { name: 'Record as ready: S02' }).click();
    await expect.poll(() => api.sent('POST', post(1)).length).toBe(2);
    expect(api.sent('POST', post(1)).map((r) => r.body)).toEqual([
      { ready: true, note: null },
      { ready: true, note: null },
    ]);
  });

  test('a hospital that nobody has recorded yet can be recorded as not ready', async ({ page }) => {
    const { api, sites } = await readiness(page, 'Coordinator');
    api.answers.set(`POST /trial/readiness/${sites[2].siteId}`, () => ({ status: 204 }));
    await page.getByRole('button', { name: 'Record as not ready: S03' }).click();
    await expect(page.getByLabel(/What is missing at S03/)).toBeFocused();
    await card(page, 'S03')
      .getByRole('button', { name: 'Record as not ready', exact: true })
      .click();
    await expect
      .poll(() => api.sent('POST', `/trial/readiness/${sites[2].siteId}`).map((r) => r.body))
      .toEqual([{ ready: false, note: null }]);
    expect(
      api.sent('POST', `/trial/readiness/${sites[2].siteId}`)[0].headers['x-user-activity'],
    ).toBe('1');
  });

  test('fits a phone without sideways scrolling', async ({ page }) => {
    await readiness(page, 'FieldCoordinator');
    await page.setViewportSize({ width: 390, height: 844 });
    await shot(page, 'phone');
    const wide = await page.evaluate(
      () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
    );
    expect(wide).toBeLessThanOrEqual(0);
  });

  test('the principal investigator reads and records nothing', async ({ page }) => {
    await readiness(page, 'PI');
    await expect(page.getByRole('button', { name: /^Record/ })).toHaveCount(0);
  });
});
