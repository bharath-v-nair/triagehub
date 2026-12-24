import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import type { components } from '../src/app/core/api/schema';
import { FakeApi, FakeHub, sessionFor } from './fake-api';
import { smallText } from './text-size';

type Timeline = components['schemas']['Timeline'];
const ID = '00000000-0000-7000-8000-000000000101';
const at = (time: string) => `2026-12-08T${time}:00+05:30`;
const event = (
  kind: Timeline['events'][number]['kind'],
  time: string,
  facts: Timeline['events'][number]['facts'] = {},
  role: string | null = 'Nurse',
  person: string | null = 'Asha R',
  received = time,
): Timeline['events'][number] => ({
  at: at(time),
  receivedAt: at(received),
  kind,
  role,
  person,
  facts,
});
const inputs = {
  heartRate: 118,
  systolicBp: 104,
  spo2: 95,
  temperatureC: 38.4,
  temperatureUnit: 'F',
};
const change = (
  entity: string,
  action: string,
  time: string,
  over: Partial<Timeline['changes'][number]> = {},
): Timeline['changes'][number] => ({
  at: at(time),
  role: 'Nurse',
  person: 'Asha R',
  action,
  entity,
  fields: [],
  intact: true,
  ...over,
});

/** S10 patient timeline (ADR 0042), with a made-up visit: an offline triage that arrived late, a lowered zone and a changed row. */
const VISIT: Timeline = {
  visit: {
    siteCode: 'S01',
    token: '101',
    day: '2026-12-08',
    arrivedAt: at('09:02'),
    zone: 'red',
    outcome: 'admitted_icu',
    left: null,
  },
  readings: true,
  events: [
    event('arrived', '09:02', { mode: 'walk_in' }, 'DEO', 'Binu T'),
    event(
      'triaged',
      '09:14',
      {
        zone: 'green',
        rules: 'yellow',
        server: 'yellow',
        reason: 'normal_for_patient',
        offline: true,
        flags: [],
        inputs,
        note: 'Says the pulse is always high',
      },
      'Nurse',
      'Asha R',
      '09:51',
    ),
    event('retriaged', '10:20', {
      zone: 'red',
      rules: 'red',
      server: 'red',
      offline: false,
      flags: [],
      inputs: { ...inputs, spo2: 88 },
    }),
    event('doctor_seen', '10:24', { applied: true }, 'Doctor', 'Dr Anil K'),
    event('decided', '10:58', { outcome: 'admitted_icu' }, 'Doctor', 'Dr Anil K'),
  ],
  more: false,
  changes: [
    change('registration.arrival', 'timeline.view', '14:05', {
      role: 'Doctor',
      person: 'Dr Anil K',
    }),
    change('triage.arrival_state', 'update', '10:20', { fields: ['zone', 'next_retriage_due_at'] }),
    change('triage.triage', 'insert', '10:20'),
    change('triage.triage', 'insert', '09:51', { intact: false }),
    change('registration.arrival', 'insert', '09:02', { role: 'DEO', person: 'Binu T' }),
  ],
};

async function open(page: Page, role: 'Doctor' | 'ClinicalArchitect' = 'Doctor') {
  const api = new FakeApi({
    ...sessionFor(role, 'Dr Anil K'),
    deviceKind: 'laptop',
    central: role === 'ClinicalArchitect',
  });
  api.signedIn = api.account;
  api.answers.set('GET /timeline', () => ({ status: 200, body: { arrivalId: ID } }));
  api.answers.set(`GET /timeline/${ID}`, () => ({ status: 200, body: VISIT }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await page.goto('/');
  await page.getByRole('link', { name: 'Timeline' }).click();
  return api;
}
async function find(page: Page) {
  await page.getByLabel('Day of the token').fill('2026-12-08');
  await page.getByLabel('Token', { exact: true }).fill('101');
  await page.getByRole('button', { name: 'Show the visit' }).click();
  await expect(page.getByRole('heading', { name: 'Token 101, S01' })).toBeVisible();
}

test.describe('S10 patient timeline', () => {
  test('a doctor finds a visit by its token and reads it in order', async ({ page }) => {
    await open(page);
    await expect(page.getByLabel('Hospital code')).toBeHidden();
    await find(page);
    const events = page.getByRole('region', { name: 'Token 101, S01' });
    await expect(events.getByRole('heading', { level: 3 })).toHaveText([
      /Arrived/,
      /First triage/,
      /Re-triage/,
      /Seen by a doctor/,
      /Doctor's decision: Admitted · ICU/,
    ]);
    await expect(
      events.getByText('The rules said Yellow. Reason: normal for this patient.'),
    ).toBeVisible();
    await expect(
      events.getByText('Written without a connection. The server got it 37 min later.'),
    ).toBeVisible();
    await expect(events.getByText(/^66 min$/)).toBeVisible();
    const changes = page.getByRole('region', { name: 'Who changed or opened it' });
    await expect(changes.getByText('Visit: timeline opened')).toBeVisible();
    await expect(
      changes.getByText('1 row may have been altered after it was written'),
    ).toBeVisible();
    // The visit stays in the address.
    await expect(page).toHaveURL(/day=2026-12-08&token=101$/);
  });

  test('the architect also gives the hospital, and a wrong token says so', async ({ page }) => {
    const api = await open(page, 'ClinicalArchitect');
    await page.getByLabel('Token', { exact: true }).fill('101');
    await page.getByRole('button', { name: 'Show the visit' }).click();
    await expect(page.getByText('Give the hospital, the day and the token.')).toBeVisible();
    await page.getByLabel('Hospital code').fill('S01');
    await find(page);
    api.answers.set('GET /timeline', () => ({
      status: 404,
      body: { code: 'not_found', title: 'No visit with this token on this day' },
    }));
    await page.getByLabel('Token', { exact: true }).fill('999');
    await page.getByRole('button', { name: 'Show the visit' }).click();
    await expect(page.getByRole('alert')).toBeVisible();
    await expect(page.getByRole('heading', { name: 'Token 101, S01' })).toHaveCount(0);
  });

  for (const colorScheme of ['light', 'dark'] as const)
    test(`no accessibility findings, small text or sideways scroll, ${colorScheme}`, async ({
      page,
    }) => {
      await open(page);
      await find(page);
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      if (process.env['SHOTS'])
        await page.screenshot({
          path: `${process.env['SHOTS']}/timeline-${page.viewportSize()!.width}-${colorScheme}.png`,
        });
      const axe = new AxeBuilder({ page }).exclude('[data-testid="person"]');
      expect((await axe.analyze()).violations).toEqual([]);
      expect(await smallText(page.locator('th-timeline-screen'))).toEqual([]);
      const wide = await page
        .locator('th-timeline-screen')
        .evaluate((el) => el.scrollWidth - el.clientWidth);
      expect(wide).toBeLessThanOrEqual(0);
    });
});
