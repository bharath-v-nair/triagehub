import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

/** S19 sync (ADR 0037): conflicts that wait for a person, and what this device has not sent. */
const side = (o: object) => ({
  zone: null,
  disposition: null,
  at: '2026-12-10T05:00:00Z',
  receivedAt: null,
  by: 'Nurse S01',
  ...o,
});
const conflict = (o: object) => ({
  arrivalId: 'a',
  patient: 'Ravi K',
  createdAt: '2026-12-10T05:10:00Z',
  heldZone: null,
  first: null,
  third: null,
  outcome: null,
  note: null,
  resolvedAt: null,
  resolvedBy: null,
  ...o,
});
const items = () => [
  conflict({
    id: 'zone',
    kind: 'zone_conflict',
    token: '0307',
    heldZone: 'red',
    first: side({ zone: 'green', receivedAt: '2026-12-10T05:00:05Z' }),
    second: side({
      zone: 'red',
      at: '2026-12-10T04:54:00Z',
      receivedAt: '2026-12-10T05:10:00Z',
      by: 'Nurse two',
    }),
    choices: ['kept_urgent'],
  }),
  conflict({
    id: 'stub',
    kind: 'stub_merge',
    token: '0311',
    arrivalId: null,
    patient: null,
    second: side({ zone: 'yellow', receivedAt: '2026-12-10T05:00:05Z' }),
    choices: ['linked', 'no_patient'],
  }),
  conflict({
    id: 'two',
    kind: 'second_disposition',
    token: '0299',
    patient: 'Meera P',
    first: side({ disposition: 'admitted_ward', by: 'Dr Anil K' }),
    second: side({ disposition: 'discharged', by: 'Dr Beena M' }),
    choices: [],
  }),
  conflict({
    id: 'old',
    kind: 'zone_conflict',
    token: '0280',
    heldZone: 'yellow',
    second: null,
    choices: [],
    outcome: 'retriaged',
    resolvedAt: '2026-12-09T05:00:00Z',
    resolvedBy: 'Nurse S01',
  }),
];

async function open(page: Page) {
  const api = new FakeApi(sessionFor('Nurse', 'Nurse S01'));
  const state = { items: items(), down: false };
  api.answers.set('GET /sync-conflicts', () =>
    state.down
      ? { status: 503 }
      : {
          status: 200,
          body: {
            items: state.items,
            waiting: [
              {
                arrivalId: 'w1',
                token: '0312',
                patient: 'Unknown male ~40',
                ageYears: 40,
                sex: 'male',
                arrivedAt: '2026-12-10T04:50:00Z',
                zone: 'green',
              },
            ],
          },
        },
  );
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Sync' }).click();
  await page.getByRole('heading', { name: 'To decide (3)' }).waitFor();
  return { api, state };
}

const axe = async (page: Page) =>
  (
    await new AxeBuilder({ page })
      .include('th-sync-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze()
  ).violations.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`);
const card = (page: Page, id: string) => page.locator(`[data-conflict="${id}"]`);

test('two zones: both triages show, the board keeps the more urgent, one press ends it', async ({
  page,
}) => {
  const { api, state } = await open(page);
  await expect(card(page, 'zone')).toContainText('The board shows Red, the more urgent one');
  await expect(card(page, 'zone')).toContainText('Reached the server at 10:40');
  await expect(card(page, 'two')).toContainText('A doctor decides this.');
  api.answers.set('POST /sync-conflicts/zone/resolve', () => {
    state.items = state.items.filter((i) => i.id !== 'zone');
    return { status: 204 };
  });
  await page.getByRole('button', { name: 'I have seen the patient, keep the zone' }).press('Enter');
  await expect(page.getByRole('heading', { name: 'To decide (2)' })).toBeVisible();
  expect(api.sent('POST', '/sync-conflicts/zone/resolve')[0].body).toEqual({
    outcome: 'kept_urgent',
    note: null,
    arrivalId: null,
  });
});

test('a triage without a patient is linked by keyboard; "no such patient" needs a reason', async ({
  page,
}) => {
  const { api } = await open(page);
  const stub = card(page, 'stub');
  await stub.getByRole('button', { name: 'No such patient' }).press('Enter');
  await expect(stub.getByLabel('Why?')).toBeFocused();
  const none = stub.getByRole('button', { name: 'No such patient' });
  await expect(none).toHaveAttribute('aria-disabled', 'true');
  await none.press('Enter');
  expect(api.sent('POST', '/sync-conflicts/stub/resolve')).toHaveLength(0);
  await stub.getByRole('button', { name: 'Cancel' }).press('Enter');
  await stub.getByRole('button', { name: 'Link to a patient' }).press('Enter');
  await stub.getByLabel('Which patient?').selectOption('w1');
  expect(await axe(page)).toEqual([]);
  api.answers.set('POST /sync-conflicts/stub/resolve', () => ({
    status: 409,
    body: { code: 'already_resolved', title: 'Someone has already resolved this', status: 409 },
  }));
  await stub.getByRole('button', { name: 'Link to a patient' }).press('Enter');
  await expect(page.getByText('Someone has already resolved this.')).toBeVisible();
  expect(api.sent('POST', '/sync-conflicts/stub/resolve')[0].body).toEqual({
    outcome: 'linked',
    note: null,
    arrivalId: 'w1',
  });
});

test('without a connection the device part still works and the old list says it is old', async ({
  page,
}) => {
  const { api, state } = await open(page);
  api.answers.set('POST /sync-conflicts/zone/resolve', () => ({ status: 503 }));
  await expect(page.getByText('Everything written on this device has reached')).toBeVisible();
  state.down = true;
  await card(page, 'zone').getByRole('button').click();
  await expect(page.getByText('Not saved: this needs a connection.')).toBeVisible();
  await expect(page.getByText('What you see below may be old.')).toBeVisible();
  await expect(card(page, 'zone')).toBeVisible();
});

for (const dark of [false, true])
  test(`accessible, no small text, no sideways scroll (${dark ? 'dark' : 'light'})`, async ({
    page,
  }) => {
    await open(page);
    await page.evaluate((d) => document.documentElement.classList.toggle('dark', d), dark);
    expect(await axe(page)).toEqual([]);
    expect(await smallText(page.locator('th-sync-screen'))).toEqual([]);
    await page.setViewportSize({ width: 375, height: 812 });
    // Of this screen: the header of the staff app is laid out for tablets and desks.
    const over = await page.evaluate(() => {
      const p = document.querySelector('th-sync-screen .page')!;
      return p.scrollWidth - p.clientWidth;
    });
    expect(over).toBeLessThanOrEqual(0);
  });

test('screenshots for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  await open(page);
  for (const theme of ['light', 'dark']) {
    await page.evaluate(
      (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
      theme,
    );
    await page.screenshot({
      path: `${process.env['SHOTS']}/s19-${theme}-${page.viewportSize()!.width}.png`,
      fullPage: true,
    });
  }
});
