import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';
import { ago, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * ADR 0027 on the workstation board (S5): a recorded death leaves the zones and Not triaged for its own quiet group at the
 * bottom, "Deceased · body in the ED", with who reported it and the death register reminder; MLC badges on any row. Fail
 * safe: the desk's "no signs of life" flag stays pinned in "Needs doctor now".
 */
function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: 'Fever',
    zone,
    arrivedAt: ago(40),
    waitingMinutes: 40,
    timerState: 'on_time',
    stage: zone ? 'triaged' : 'registered',
    version: 1,
    ...o,
  };
}

test('a recorded death sits in "Deceased · body in the ED" at the bottom, not in a zone or Not triaged', async ({
  page,
}) => {
  const api = new FakeApi(sessionFor('Doctor', 'Dr Test Doctor'));
  api.board = [
    item('051', 'yellow', { mlc: 'possible' }),
    item('052', 'red', {
      mlc: 'confirmed',
      firstDoctorAt: ago(30),
      responsibleDoctorId: randomUUID(),
    }),
    item('053', null, { status: 'awaiting_death_confirmation', arrivedAt: ago(2) }),
    item('054', 'black', {
      status: 'decided',
      stage: 'decided',
      firstDoctorAt: ago(30),
      mlc: 'confirmed',
      decision: { kind: 'died_in_ed', at: ago(25), doctorName: 'Dr Anil K' },
    }),
    item('055', 'black', {
      status: 'decided',
      stage: 'decided',
      decision: { kind: 'brought_dead', at: ago(10), doctorName: null },
    }),
  ];
  await api.attach(page);
  await signIn(page);

  // 053 (no signs of life) is pinned above the table, not in it (ADR 0019 §12).
  await expect(page.getByTestId('board-row')).toHaveCount(2);
  await expect(page.getByTestId('board-row').filter({ hasText: /05[45]/ })).toHaveCount(0);
  const dead = page.getByTestId('deceased-group');
  await expect(
    page.getByRole('heading', { level: 2, name: /Deceased · body in the ED/ }),
  ).toBeVisible();
  await expect(page.getByTestId('deceased-count')).toHaveText('2');
  await expect(page.getByTestId('deceased-row')).toHaveText([
    /054.*MLC.*Died in ED · 25 min ago.*Reported by Dr Anil K · confirm in the death register/,
    /055.*Brought dead · 10 min ago.*Doctor not named · confirm in the death register/,
  ]);
  // Below the zones; no timer and no alert: neither body is in "Needs doctor now"; the desk flag still is.
  const below = await page.evaluate(
    () =>
      document.querySelector('[data-testid="deceased-group"]')!.getBoundingClientRect().top >=
      document.querySelector('.bt')!.getBoundingClientRect().bottom,
  );
  expect(below).toBe(true);
  await expect(page.getByTestId('needs-row').filter({ hasText: /05[45]/ })).toHaveCount(0);
  await expect(page.getByTestId('needs-row').filter({ hasText: '053' })).toContainText(
    'No signs of life',
  );
  await expect(dead.getByTestId('status-chip')).toHaveCount(0);

  // MLC badges: "MLC?" possible, "MLC" confirmed, with the full words for screen readers.
  const rows = page.getByTestId('board-row');
  await expect(rows.filter({ hasText: '051' }).getByTestId('mlc')).toHaveText(
    'Possible medico-legal case: MLC?',
  );
  await expect(rows.filter({ hasText: '052' }).getByTestId('mlc')).toHaveText(
    'Medico-legal case (confirmed): MLC',
  );
  // A search lists only the bodies it matches, never other tokens under its result.
  await page.getByLabel('Find token or name').fill('051');
  await expect(page.getByTestId('deceased-group')).toHaveCount(0);
  await page.getByLabel('Find token or name').fill('055');
  await expect(page.getByTestId('deceased-row')).toHaveCount(1);
  await page.getByLabel('Find token or name').fill('');
  if (process.env['SCREENSHOTS'])
    await page.screenshot({
      path: `docs/screenshots/s5-board-deceased-${test.info().project.name}.png`,
      fullPage: true,
    });
});
