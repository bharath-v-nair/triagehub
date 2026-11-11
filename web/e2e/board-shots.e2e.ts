import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';

/**
 * Review screenshots of a busy board (design review before merge): all three zones, long names and complaints, critical
 * rows, the Key open, a status tooltip, the columns view. Runs only with SCREENSHOTS=1, once (desk project), and sets
 * its own viewports: the 14" laptop (1470×956), a 1280×800 laptop and a portrait tablet (800×1280).
 *   SCREENSHOTS=1 npx playwright test board-shots --project=desk
 */
test.skip(
  () => !process.env['SCREENSHOTS'] || test.info().project.name !== 'desk',
  'review screenshots: SCREENSHOTS=1, desk project only',
);

const MIN = 60_000;
const ago = (m: number) => new Date(Date.now() - m * MIN).toISOString();
const inMin = (m: number) => new Date(Date.now() + m * MIN).toISOString();
const shot = (page: Page, name: string) =>
  page.screenshot({ path: `docs/screenshots/board-${name}.png` });

const dr = { jv: randomUUID(), fr: randomUUID(), hk: randomUUID(), lj: randomUUID() };
const people: [name: string, sex: string, age: number][] = [
  ['A. Anjali Menon (syn)', 'female', 34],
  ['R. Rajesh Kumar (syn)', 'male', 58],
  ['F. Fathima Beevi (syn)', 'female', 71],
  ['S. Suresh Pillai (syn)', 'male', 45],
  ['L. Lakshmi Amma (syn)', 'female', 82],
  ['M. Mohammed Shafi (syn)', 'male', 27],
  ['S. Sreekutty Raj (syn)', 'female', 19],
  ['T. Thomas Varghese (syn)', 'male', 63],
  ['D. Devika Nair (syn)', 'female', 8],
  ['A. Abdul Rasheed (syn)', 'male', 49],
  ['M. Meenakshi Sundaram Iyer Venkataraman (syn)', 'female', 66],
  ['J. Joseph Mathew (syn)', 'male', 38],
  ['N. Nisha Thampi (syn)', 'female', 29],
  ['A. Arun Prakash (syn)', 'male', 52],
  ['B. Beena George (syn)', 'female', 44],
  ['K. Krishnan Nambiar (syn)', 'male', 76],
  ['S. Shalini Das (syn)', 'female', 31],
  ['V. Vinod Chandran (syn)', 'male', 41],
  ['R. Rukhiya Beevi (syn)', 'female', 55],
  ['G. Gopakumar Unnithan (syn)', 'male', 68],
];
// One person per row: a repeated name would read as a duplicate registration.
const complaints = [
  'chest_pain',
  'active_bleed_hematemesis_haemoptysis_epistaxis_haematuria',
  'high_grade_fever_with_delirium',
  'altered_sensorium',
  'h_o_syncope',
  'snake_scorpion_bite',
  'multiple_injuries',
  'pallor_with_oedema_breathlessness',
];

let n = 0;
function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  const [displayName, sex, ageYears] = people[n % people.length]!;
  const mainComplaint = zone ? complaints[n % complaints.length] : null;
  n++;
  return {
    arrivalId: randomUUID(),
    token,
    displayName,
    ageYears,
    sex,
    mainComplaint,
    zone,
    arrivedAt: ago(10),
    waitingMinutes: 10,
    timerState: 'on_time',
    stage: zone ? 'triaged' : 'registered',
    nextRetriageDueAt: inMin(25),
    version: 1,
    // Who triaged (ADR 0022): mostly nurses, sometimes the doctor.
    ...(zone
      ? n % 4 === 0
        ? { triagedByName: 'Dr Joseph V', triagedByRole: 'Doctor' }
        : { triagedByName: ['Asha R', 'Bindu S', 'Remya K'][n % 3], triagedByRole: 'Nurse' }
      : {}),
    ...o,
  };
}
const seen = (d: string) => ({ responsibleDoctorId: d, stage: 'seen', status: 'in_treatment' });

function board() {
  n = 0;
  return [
    item('251', null, { arrivedAt: ago(4) }),
    item('252', null, { arrivedAt: ago(1) }),
    item('248', null, { status: 'awaiting_death_confirmation', arrivedAt: ago(2) }),
    item('236', 'red', { arrivedAt: ago(26) }),
    item('241', 'red', { arrivedAt: ago(4) }),
    item('230', 'red', {
      arrivedAt: ago(48),
      ...seen(dr.jv),
      nextRetriageDueAt: ago(7),
      timerState: 'overdue',
    }),
    item('244', 'yellow', {
      arrivedAt: ago(14),
      alert: {
        triageId: randomUUID(),
        reasons: ['more_urgent'],
        confirmedZone: 'yellow',
        serverZone: 'red',
      },
    }),
    item('233', 'yellow', { arrivedAt: ago(41), nextRetriageDueAt: ago(9), timerState: 'overdue' }),
    item('239', 'yellow', {
      arrivedAt: ago(24),
      nextRetriageDueAt: inMin(4),
      timerState: 'due_soon',
    }),
    item('242', 'yellow', { arrivedAt: ago(12) }),
    item('202', 'yellow', { arrivedAt: ago(70), ...seen(dr.fr) }),
    item('213', 'yellow', { arrivedAt: ago(66), ...seen(dr.hk) }),
    item('222', 'yellow', {
      arrivedAt: ago(62),
      ...seen(dr.hk),
      nextRetriageDueAt: inMin(5),
      timerState: 'due_soon',
    }),
    item('232', 'green', { arrivedAt: ago(131) }),
    item('246', 'green', { arrivedAt: ago(95) }),
    item('250', 'green', { arrivedAt: ago(33) }),
    item('253', 'green', { arrivedAt: ago(8) }),
    item('245', 'green', { arrivedAt: ago(80), ...seen(dr.jv) }),
    item('211', 'green', { arrivedAt: ago(150), ...seen(dr.lj) }),
  ];
}

async function open(page: Page, deviceKind: 'workstation' | 'tablet') {
  const api = new FakeApi({ ...sessionFor('Doctor', 'Dr Anil Kumar'), deviceKind });
  api.doctors = [
    { staffId: dr.jv, displayName: 'Dr Joseph Varghese' },
    { staffId: dr.fr, displayName: 'Dr Faisal Rasheed' },
    { staffId: dr.hk, displayName: 'Dr Hari Krishnan' },
    { staffId: dr.lj, displayName: 'Dr Lakshmi Jose' },
  ];
  api.board = board();
  await api.attach(page);
  await signIn(page);
  if (!page.url().endsWith('/board')) await page.goto('/board');
  await expect(page.getByTestId('board-row').first()).toBeVisible();
  await expect(
    page
      .getByText(/Dr (Joseph|J) Varghese/)
      .filter({ visible: true })
      .first(),
  ).toBeVisible();
}

test('board review screenshots', async ({ page }) => {
  test.setTimeout(120_000);
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await open(page, 'workstation');
  for (const [w, h] of [
    [1470, 956],
    [1280, 800],
  ] as const) {
    await page.setViewportSize({ width: w, height: h });
    await page.mouse.move(2, h - 2);
    await shot(page, `table-${w}x${h}`);
  }
  await page.setViewportSize({ width: 1470, height: 956 });
  await page.getByRole('button', { name: 'Key' }).click();
  await expect(page.getByRole('dialog', { name: 'Board key' })).toBeVisible();
  await shot(page, 'key-open-1470x956');
  await page.keyboard.press('Escape');
  await page.getByTestId('board-row').filter({ hasText: '233' }).getByTestId('status-chip').hover();
  await expect(page.getByRole('tooltip').first()).toBeVisible();
  await shot(page, 'chip-hover-1470x956');
  await page.mouse.move(2, 950);
  await page.getByRole('button', { name: 'Columns' }).click();
  for (const [w, h] of [
    [1470, 956],
    [1280, 800],
  ] as const) {
    await page.setViewportSize({ width: w, height: h });
    await expect(page.getByTestId('zone-card').first()).toBeVisible();
    await shot(page, `columns-${w}x${h}`);
  }
  await page.getByRole('button', { name: 'Table' }).click();
});

test('board review screenshots, portrait tablet', async ({ page }) => {
  await page.emulateMedia({ reducedMotion: 'reduce' });
  await page.setViewportSize({ width: 800, height: 1280 });
  await open(page, 'tablet');
  await shot(page, 'table-tablet-800x1280');
  await page.getByRole('button', { name: 'Columns' }).click();
  await expect(page.getByTestId('zone-card').first()).toBeVisible();
  await shot(page, 'columns-tablet-800x1280');
});
