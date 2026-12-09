import { randomUUID } from 'node:crypto';
import { type Page, test } from '@playwright/test';
import { FakeApi, FakeHub, type FakeSession, sessionFor, signIn } from './fake-api';
import { openWall, wallApi } from './wall-board-data';
import { ago, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * Review screenshots of the app frame for every role (design review before merge): the registration desk, the nurse's
 * tablet, the doctor's workstation, the manager's and the admin's laptops, the wall TV, sign-in and the lock screen,
 * plus the status dot's tooltip and the offline state. Runs only with SCREENSHOTS=1, once (desk project), at the 14"
 * laptop (1470×956), a 1280×800 laptop and a portrait tablet (800×1280).
 *   SCREENSHOTS=1 npx playwright test frame-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const SIZES = [
  ['1470', { width: 1470, height: 956 }],
  ['1280', { width: 1280, height: 800 }],
  ['tablet', { width: 800, height: 1280 }],
] as const;
const DIR = process.env['SHOTS_DIR'] ?? 'docs/screenshots';
const shot = (page: Page, name: string) => page.screenshot({ path: `${DIR}/frame-${name}.png` });

const row = (token: string, zone: string | null, name: string, waited: number) => ({
  arrivalId: randomUUID(),
  token,
  displayName: name,
  ageYears: 40,
  sex: 'female',
  mainComplaint: zone ? 'chest_pain' : null,
  zone,
  arrivedAt: ago(waited),
  waitingMinutes: waited,
  timerState: 'on_time',
  stage: zone ? 'triaged' : 'registered',
  nextRetriageDueAt: null,
  version: 1,
});

async function staff(page: Page, account: FakeSession) {
  const api = new FakeApi(account);
  api.board = [
    row('041', 'red', 'A. Anjali Menon (syn)', 4),
    row('042', 'yellow', 'R. Rajesh Kumar (syn)', 12),
    row('043', 'green', 'F. Fathima Beevi (syn)', 25),
    row('044', null, 'S. Suresh Pillai (syn)', 2),
  ];
  api.answers.set('GET /ops/summary', () => ({ status: 503, body: {} }));
  await api.attach(page);
  const hub = new FakeHub();
  await hub.attach(page, api);
  await signIn(page);
  await page.getByRole('banner').getByRole('heading', { level: 1 }).waitFor();
  await page.waitForLoadState('networkidle');
  return { api, hub };
}

const ROLES: [name: string, account: () => FakeSession][] = [
  ['desk', () => sessionFor('DEO', 'Shabna T')],
  ['nurse', () => sessionFor('Nurse', 'Asha R')],
  ['doctor', () => sessionFor('Doctor', 'Dr Anil K')],
  ['manager', () => ({ ...sessionFor('HospitalManager', 'Leela P'), deviceKind: 'laptop' })],
  ['admin', () => ({ ...sessionFor('Admin', 'Vinod C'), deviceKind: 'laptop' })],
];

for (const [label, size] of SIZES) {
  test.describe(`frame at ${label}`, () => {
    test.use({ viewport: size });

    for (const [role, account] of ROLES) {
      test(role, async ({ page }) => {
        await staff(page, account());
        await shot(page, `${role}-${label}`);
      });
    }

    test('sign-in, lock, tooltips and offline', async ({ page }) => {
      await new FakeApi(sessionFor('Nurse')).attach(page);
      await page.goto('/signin');
      await page.waitForLoadState('networkidle');
      await shot(page, `signin-${label}`);

      await page.context().clearCookies();
      const { hub } = await staff(page, sessionFor('Nurse', 'Asha R'));
      await page.getByTestId('live-status').hover();
      await shot(page, `nurse-tip-live-${label}`);
      const storage = page.getByTestId('storage-warning');
      if (await storage.count()) {
        await storage.hover();
        await shot(page, `nurse-tip-storage-${label}`);
      }
      await page.mouse.move(1, 1);
      hub.close();
      await page.waitForTimeout(1500);
      await shot(page, `nurse-reconnecting-${label}`);
      // The longest line the connection chip can carry: offline with a queue (it gives way, the title keeps its room).
      await page.evaluate(() => window.dispatchEvent(new Event('offline')));
      await page.getByTestId('person').hover();
      await shot(page, `nurse-person-tip-${label}`);
      await page.getByRole('button', { name: 'Lock / Switch user' }).click();
      await shot(page, `lock-${label}`);
    });

    test('wall', async ({ page }) => {
      await openWall(page, wallApi());
      await shot(page, `wall-${label}`);
    });
  });
}
