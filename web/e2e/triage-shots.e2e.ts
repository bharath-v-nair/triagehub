import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';

/**
 * Review screenshots of the triage screen (design review before merge): a critical and a minor patient, as a Nurse and
 * as a Doctor, at the portrait tablet (800×1280), the landscape tablet (1280×800) and the 14" laptop (1470×956).
 * Runs only with SCREENSHOTS=1, once (desk project), and sets its own viewports. SHOTS_TAG names the set (before/after).
 *   SCREENSHOTS=1 SHOTS_TAG=after npx playwright test triage-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const TAG = process.env['SHOTS_TAG'] ?? 'after';
const MIN = 60_000;
const ago = (m: number) => new Date(Date.now() - m * MIN).toISOString();
const inMin = (m: number) => new Date(Date.now() + m * MIN).toISOString();
const SIZES = [
  [800, 1280],
  [1280, 800],
  [1470, 956],
] as const;

function item(
  token: string,
  name: string,
  sex: string,
  age: number,
  o: Record<string, unknown> = {},
) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: name,
    ageYears: age,
    sex,
    mainComplaint: null,
    zone: null,
    arrivedAt: ago(6),
    waitingMinutes: 6,
    timerState: 'on_time',
    stage: 'registered',
    status: 'waiting',
    nextRetriageDueAt: null,
    version: 1,
    ...o,
  };
}

const board = () => [
  item('061', 'R. Rajesh Kumar (syn)', 'male', 58, { arrivedAt: ago(3) }),
  item('062', 'S. Sreekutty Raj (syn)', 'female', 19, { arrivedAt: ago(1) }),
  item('063', 'M. Meenakshi Sundaram Iyer Venkataraman (syn)', 'female', 66, { arrivedAt: ago(9) }),
  item('048', 'L. Lakshmi Amma (syn)', 'female', 82, {
    zone: 'red',
    stage: 'triaged',
    mainComplaint: 'chest_pain',
    arrivedAt: ago(30),
    nextRetriageDueAt: ago(4),
    timerState: 'overdue',
  }),
  item('052', 'T. Thomas Varghese (syn)', 'male', 63, {
    zone: 'yellow',
    stage: 'triaged',
    arrivedAt: ago(22),
    nextRetriageDueAt: inMin(3),
    timerState: 'due_soon',
  }),
  item('055', 'N. Nisha Thampi (syn)', 'female', 29, {
    zone: 'green',
    stage: 'triaged',
    arrivedAt: ago(40),
    nextRetriageDueAt: inMin(50),
  }),
];

async function open(page: Page, role: 'Nurse' | 'Doctor') {
  const name = role === 'Doctor' ? 'Dr Anil Kumar' : 'Asha R';
  const api = new FakeApi({ ...sessionFor(role, name), deviceKind: 'tablet' });
  api.board = board();
  await api.attach(page);
  await signIn(page);
  // A doctor lands on the board (ADR 0022 §5) with Triage one tap away on the rail.
  await expect(page).toHaveURL(role === 'Doctor' ? /\/board$/ : /\/triage$/);
  if (role === 'Doctor') await page.getByRole('link', { name: 'Triage' }).click();
  await expect(page.getByTestId('retriage-row').first()).toBeVisible();
}

const shot = (page: Page, name: string) =>
  page.screenshot({ path: `docs/screenshots/triage-${TAG}-${name}.png` });

async function fill(page: Page, v: Record<string, string>) {
  for (const [label, value] of Object.entries(v))
    await page.getByLabel(label, { exact: true }).fill(value);
}

async function critical(page: Page) {
  await page.getByTestId('retriage-row').filter({ hasText: '061' }).click();
  await page.getByRole('radio', { name: 'Patent airway' }).click();
  await fill(page, {
    'Resp. rate (/min)': '28',
    'SpO2 (%)': '89',
    'Pulse (/min)': '124',
    'Systolic BP (mmHg)': '96',
    'Diastolic BP (mmHg)': '60',
  });
  await page.getByRole('radio', { name: 'Alert', exact: true }).click();
  await expect(page.getByTestId('suggestion')).toContainText('Red');
}

async function minor(page: Page) {
  // Portrait shows one pane: back to the list first.
  const back = page.getByRole('button', { name: /^Back to list/ });
  if (await back.isVisible()) {
    await back.click();
    const leave = page.getByRole('button', { name: 'Leave without saving' });
    // Either the list comes back, or (readings entered) the form asks first.
    await leave.waitFor({ timeout: 1500 }).then(
      () => leave.click(),
      () => undefined,
    );
  }
  await page.getByTestId('retriage-row').filter({ hasText: '062' }).click();
  await page.getByRole('radio', { name: 'Patent airway' }).click();
  await fill(page, {
    'Resp. rate (/min)': '16',
    'SpO2 (%)': '99',
    'Pulse (/min)': '82',
    'Systolic BP (mmHg)': '118',
    'Diastolic BP (mmHg)': '76',
    'Temperature (°F)': '98.6',
  });
  await page.getByRole('radio', { name: 'Alert', exact: true }).click();
  const preg = page.getByRole('radiogroup', { name: 'Pregnant' });
  if (await preg.isVisible()) await preg.getByRole('radio', { name: 'No', exact: true }).click();
  await page
    .getByRole('radiogroup', { name: 'Suspected cervical spine injury' })
    .getByRole('radio', { name: 'No', exact: true })
    .click();
  await page.getByRole('button', { name: 'Fever', exact: true }).click();
  await expect(page.getByTestId('suggestion')).toContainText('Green');
}

for (const role of ['Nurse', 'Doctor'] as const) {
  test(`triage review screenshots as ${role}`, async ({ page }) => {
    test.setTimeout(180_000);
    await page.emulateMedia({ reducedMotion: 'reduce' });
    const r = role.toLowerCase();
    for (const [w, h] of SIZES) {
      await page.setViewportSize({ width: w, height: h });
      if (w === SIZES[0][0]) await open(page, role);
      await shot(page, `${r}-list-${w}x${h}`);
      await critical(page);
      await shot(page, `${r}-critical-${w}x${h}`);
      if (w === 800) {
        await page
          .getByRole('navigation', { name: 'Form sections' })
          .getByRole('button', { name: 'Injury' })
          .click();
        await page.getByRole('button', { name: 'Fall (stairs), 1 more' }).click();
        await shot(page, `${r}-injury-${w}x${h}`);
      }
      await minor(page);
      await shot(page, `${r}-minor-${w}x${h}`);
      if (w === 800) {
        await page.getByRole('button', { name: /^Confirm/ }).click();
        await shot(page, `${r}-confirm-${w}x${h}`);
        await page.getByRole('button', { name: 'No, wrong patient' }).click();
      }
      await page.reload();
      await expect(page.getByTestId('retriage-row').first()).toBeVisible();
    }
  });
}
