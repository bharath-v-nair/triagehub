import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';
import { setDark } from './theme';

/** S18 setup (ADR 0036): people, devices and hospitals, for the central admin; one hospital for its own admin (ADR 0049). */
const site = (n: number) => `01930000-0000-7000-8000-${String(n).padStart(12, '0')}`;
const NURSE = '01930000-0020-7000-8000-000000000001';
const PI = '01930000-0020-7000-8000-000000000002';
const DEVICE = '01930000-0021-7000-8000-000000000001';

const person = (o: object) => ({
  isActive: true,
  hasPassword: true,
  hasTotp: false,
  roles: ['Nurse'],
  siteId: site(1),
  lastShiftAt: '2026-12-10T05:00:00Z',
  self: false,
  canChange: true,
  ...o,
});
const device = (o: object) => ({
  siteId: site(1),
  kind: 'tablet',
  enrolledAt: '2026-11-08T05:00:00Z',
  lastSeenAt: '2026-12-10T05:00:00Z',
  revokedAt: null,
  careAreas: null,
  ...o,
});

async function open(page: Page) {
  const api = new FakeApi({
    ...sessionFor('Admin', 'Admin central'),
    deviceKind: 'laptop',
    central: true,
  });
  api.answers.set('GET /admin/setup', () => ({
    status: 200,
    body: {
      staff: [
        person({
          id: 'me',
          userName: 'central.admin',
          displayName: 'Admin central',
          roles: ['Admin'],
          siteId: null,
          hasTotp: true,
          self: true,
          canChange: false,
        }),
        person({ id: NURSE, userName: 's01.nurse', displayName: 'Nurse S01' }),
        person({
          id: 'n2',
          userName: 's02.nurse',
          displayName: 'Nurse S02',
          siteId: site(2),
          isActive: false,
        }),
        person({
          id: PI,
          userName: 'central.pi',
          displayName: 'PI central',
          roles: ['PI'],
          siteId: null,
          lastShiftAt: null,
        }),
      ],
      devices: [
        device({ id: 'd2', label: 'Old tablet', revokedAt: '2026-12-01T05:00:00Z' }),
        device({ id: DEVICE, label: 'Triage tablet 1' }),
        device({ id: 'd3', label: 'Waiting room', kind: 'display', siteId: site(2) }),
      ],
    },
  }));
  api.answers.set('GET /admin/sites', () => ({
    status: 200,
    body: [1, 2, 3, 4, 5, 6, 7].map((n) => ({
      id: site(n),
      code: `S0${n}`,
      name: `Site ${n}`,
      district: null,
      isLead: n === 1,
    })),
  }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Setup' }).click();
  await page.getByRole('row', { name: /Nurse S01/ }).waitFor();
  return api;
}

const axe = async (page: Page) =>
  (
    await new AxeBuilder({ page })
      .include('th-setup-screen')
      .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
      .analyze()
  ).violations.map((v) => `${v.id}: ${v.nodes[0]?.target.join(' ')}`);

test('a person is added by keyboard and the password is shown once', async ({ page }) => {
  const api = await open(page);
  await page.getByRole('button', { name: 'Add a person' }).press('Enter');
  await expect(page.getByRole('heading', { name: 'Add a person' })).toBeFocused();
  const add = page.getByRole('button', { name: 'Add and show the password' });
  await expect(add).toHaveAttribute('aria-disabled', 'true');
  await page.getByLabel('Name', { exact: true }).fill('Asha R');
  await page.getByLabel('User name').fill('Asha R');
  await expect(page.getByText('A user name has 3 or more small letters')).toBeVisible();
  await page.getByLabel('User name').fill('asha.r');
  const form = page.locator('form');
  await form.getByLabel('Hospital').selectOption({ label: 'S03 · Site 3' });
  await expect(form.getByLabel('System admin')).toHaveCount(0); // hospital and central roles never mix
  await form.getByLabel('Hospital admin').check();
  await form.getByLabel('Triage nurse').check();
  await expect(form.getByLabel('Hospital admin')).not.toBeChecked(); // an admin has no second role
  expect(await axe(page)).toEqual([]);
  api.answers.set('POST /admin/staff', () => ({
    status: 201,
    body: { id: 'x', password: 'abcd-efgh-jkmn-pqrs' },
  }));
  await add.press('Enter');
  const secret = page.locator('[data-secret]');
  await expect(secret).toHaveText('abcd-efgh-jkmn-pqrs');
  await expect(page.locator('#su-secret')).toBeFocused();
  expect(api.sent('POST', '/admin/staff')[0].body).toEqual({
    userName: 'asha.r',
    displayName: 'Asha R',
    roles: ['Nurse'],
    siteId: site(3),
  });
  expect(await axe(page)).toEqual([]);
  // No other form opens above a password that nobody has written down yet.
  await page.getByRole('button', { name: 'Change Nurse S01' }).click();
  await expect(page.locator('form')).toHaveCount(0);
  await page.getByRole('button', { name: 'I have it, close' }).click();
  await expect(secret).toHaveCount(0);
  await expect(page.getByRole('button', { name: 'Add a person' })).toBeFocused();
});

test('a block asks twice; a refusal shows the reason; nobody opens their own row', async ({
  page,
}) => {
  const api = await open(page);
  await expect(page.getByRole('button', { name: 'Change Admin central' })).toHaveCount(0);
  await expect(page.getByRole('row', { name: /PI central/ })).toContainText('No authenticator key');
  await expect(page.getByRole('row', { name: /Nurse S02/ })).toContainText('Blocked');
  await page.getByRole('button', { name: 'Change Nurse S01' }).click();
  await page.getByRole('button', { name: 'Block', exact: true }).click();
  expect(api.sent('PUT', `/admin/staff/${NURSE}/active`)).toHaveLength(0);
  api.answers.set(`PUT /admin/staff/${NURSE}/active`, () => ({
    status: 409,
    body: { code: 'not_yourself', title: 'Another admin changes your own access', status: 409 },
  }));
  const yes = page.getByRole('button', { name: 'Yes, block and sign out' });
  await yes.click();
  await expect(page.getByText('Another admin changes your own access.')).toBeVisible();
  api.answers.set(`PUT /admin/staff/${NURSE}/active`, () => ({ status: 204 }));
  await yes.click();
  await expect(page.getByText('Nurse S01 is blocked and signed out.')).toBeVisible();
  expect(api.sent('PUT', `/admin/staff/${NURSE}/active`).at(-1)!.body).toEqual({ active: false });
});

test('a device gets a code, a screen is paired by its own code, and a revoke asks first', async ({
  page,
}) => {
  const api = await open(page);
  await page.getByRole('button', { name: 'Devices' }).click();
  const rows = page.locator('tbody tr');
  await expect(rows.last()).toContainText('Old tablet'); // revoked ones come last
  await page.getByRole('button', { name: 'Add a device' }).click();
  const form = page.locator('form');
  await form.getByLabel('Name on lists').fill('Triage tablet 2');
  await form.getByLabel('Hospital').selectOption({ label: 'S01 · Site 1' });
  api.answers.set('POST /admin/enrolment-codes', () => ({
    status: 201,
    body: { code: '482913', expiresAt: '2026-12-10T06:00:00Z' },
  }));
  await page.getByRole('button', { name: 'Show the code' }).click();
  await expect(page.locator('[data-secret]')).toHaveText('482913');
  await page.getByRole('button', { name: 'I have it, close' }).click();

  await page.getByRole('button', { name: 'Add a device' }).click();
  await form.getByLabel('Kind').selectOption('wall_board');
  await form.getByLabel('Name on lists').fill('Wall board');
  await form.getByLabel('Hospital').selectOption({ label: 'S01 · Site 1' });
  await expect(page.getByText('Type the 6 digits that the screen shows.')).toBeVisible();
  await form.getByLabel('Code on the screen').fill('135 790');
  api.answers.set('POST /admin/display-pairings', () => ({ status: 204 }));
  await page.getByRole('button', { name: 'Pair the screen' }).click();
  await expect(page.getByText('Paired. The screen starts now.')).toBeVisible();
  expect(api.sent('POST', '/admin/display-pairings')[0].body).toEqual({
    code: '135790',
    siteId: site(1),
    kind: 'wall_board',
    label: 'Wall board',
  });

  await page.getByRole('button', { name: 'Revoke Triage tablet 1 at S01' }).click();
  expect(api.sent('POST', `/admin/devices/${DEVICE}/revoke`)).toHaveLength(0);
  await expect(page.getByRole('button', { name: 'Keep' })).toBeFocused();
  api.answers.set(`POST /admin/devices/${DEVICE}/revoke`, () => ({ status: 204 }));
  await page.getByRole('button', { name: 'Yes, revoke it now' }).click();
  await expect(page.getByText('Triage tablet 1 is revoked.')).toBeVisible();
});

for (const tab of ['People', 'Devices', 'Hospitals'])
  test(`${tab}: accessibility in light and dark, text size, no sideways scroll`, async ({
    page,
  }) => {
    await open(page);
    await page.getByRole('button', { name: tab, exact: true }).click();
    for (const dark of [false, true]) {
      await setDark(page, dark);
      expect(await axe(page)).toEqual([]);
    }
    expect(await smallText(page.locator('th-setup-screen'))).toEqual([]);
    const over = await page.evaluate(() => document.documentElement.scrollWidth - innerWidth);
    expect(over).toBeLessThanOrEqual(0);
  });

test('on a phone the form fits the screen while the table scrolls beside it', async ({ page }) => {
  await open(page);
  await page.setViewportSize({ width: 375, height: 812 });
  await page.getByRole('button', { name: 'Change Nurse S01' }).click();
  const save = await page.getByRole('button', { name: 'Save' }).boundingBox();
  expect(save!.x).toBeGreaterThanOrEqual(0);
  expect(save!.x + save!.width).toBeLessThanOrEqual(375);
});

test('a hospital gets a name', async ({ page }) => {
  const api = await open(page);
  await page.getByRole('button', { name: 'Hospitals' }).click();
  await page.getByRole('button', { name: 'Change S03' }).click();
  await page.locator('form').getByLabel('Name').fill('Hill hospital');
  api.answers.set(`PUT /admin/sites/${site(3)}`, () => ({ status: 204 }));
  await page.getByRole('button', { name: 'Save' }).click();
  await expect(page.getByText('Hospital saved.')).toBeVisible();
  expect(api.sent('PUT', `/admin/sites/${site(3)}`)[0].body).toEqual({
    name: 'Hill hospital',
    district: null,
  });
});

async function openOwn(page: Page) {
  const api = new FakeApi({
    ...sessionFor('Admin', 'Latha M'),
    deviceKind: 'laptop',
    central: false,
  });
  api.answers.set('GET /admin/setup', () => ({
    status: 200,
    body: {
      staff: [
        person({
          id: 'me',
          userName: 'latha.m',
          displayName: 'Latha M',
          roles: ['Admin'],
          self: true,
          canChange: false,
        }),
        person({
          id: 'a2',
          userName: 'biju.k',
          displayName: 'Biju K',
          roles: ['Admin'],
          canChange: false,
        }),
        person({ id: NURSE, userName: 's01.nurse', displayName: 'Nurse S01' }),
      ],
      devices: [device({ id: DEVICE, label: 'Triage tablet 1' })],
    },
  }));
  api.answers.set('GET /admin/sites', () => ({
    status: 200,
    body: [{ id: site(1), code: 'S01', name: 'Site 1', district: null, isLead: true }],
  }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Setup' }).click();
  await page.getByRole('row', { name: /Nurse S01/ }).waitFor();
  return api;
}

test('a hospital admin works on the own hospital only', async ({ page }) => {
  const api = await openOwn(page);
  await expect(page.getByRole('heading', { name: 'S01 · Site 1' })).toBeVisible();
  await expect(page.getByRole('button', { name: 'Hospitals' })).toHaveCount(0);
  await expect(page.getByLabel('Hospital', { exact: true })).toHaveCount(0);
  await expect(page.getByRole('row', { name: /Biju K/ })).toContainText('Central admin only');
  await expect(page.getByRole('button', { name: /^Change/ })).toHaveCount(1);
  for (const dark of [false, true]) {
    await setDark(page, dark);
    expect(await axe(page)).toEqual([]);
  }

  await page.getByRole('button', { name: 'Add a person' }).click();
  const form = page.locator('form');
  await expect(form.getByLabel('Hospital admin')).toHaveCount(0);
  await page.getByLabel('Name', { exact: true }).fill('Asha R');
  await page.getByLabel('User name').fill('asha.r');
  await form.getByLabel('Triage nurse').check();
  api.answers.set('POST /admin/staff', () => ({
    status: 201,
    body: { id: 'x', password: 'abcd-efgh-jkmn-pqrs' },
  }));
  await page.getByRole('button', { name: 'Add and show the password' }).click();
  await expect(page.locator('[data-secret]')).toBeVisible();
  expect(api.sent('POST', '/admin/staff')[0].body).toMatchObject({ siteId: site(1) });
  await page.getByRole('button', { name: 'I have it, close' }).click();

  await page.getByRole('button', { name: 'Devices' }).click();
  await page.getByRole('button', { name: 'Add a device' }).click();
  await form.getByLabel('Kind').selectOption('display');
  await form.getByLabel('Name on lists').fill('Waiting room TV');
  await form.getByLabel('Code on the screen').fill('135790');
  api.answers.set('POST /admin/display-pairings', () => ({ status: 204 }));
  await page.getByRole('button', { name: 'Pair the screen' }).click();
  await expect(page.getByText('Paired. The screen starts now.')).toBeVisible();
  expect(api.sent('POST', '/admin/display-pairings')[0].body).toMatchObject({ siteId: site(1) });
});

test('screenshots of the hospital admin for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  await openOwn(page);
  const shot = (name: string) =>
    page.screenshot({
      path: `${process.env['SHOTS']}/s18-own-${name}-${page.viewportSize()!.width}.png`,
      fullPage: true,
    });
  await shot('people');
  await setDark(page, true);
  await page.getByRole('button', { name: 'Change Nurse S01' }).click();
  await shot('change-dark');
  await setDark(page, false);
  await page.getByRole('button', { name: 'Devices' }).click();
  await page.getByRole('button', { name: 'Add a device' }).click();
  await shot('device');
});

test('screenshots for review', async ({ page }) => {
  test.skip(!process.env['SHOTS'], 'SHOTS=<folder> writes them');
  await open(page);
  await page.getByRole('button', { name: 'Change PI central' }).click();
  for (const theme of ['light', 'dark']) {
    await page.evaluate(
      (t) => document.documentElement.classList.toggle('dark', t === 'dark'),
      theme,
    );
    await page.screenshot({
      path: `${process.env['SHOTS']}/s18-${theme}-${page.viewportSize()!.width}.png`,
      fullPage: true,
    });
  }
});
