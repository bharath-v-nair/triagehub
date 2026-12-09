import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';
import { ago, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * "Triaged by" on the board (ADR 0022: nurses and doctors both triage): quiet words after the complaint with the author
 * and their role, the whole sentence on hover, focus or tap and in its accessible name; never a new wide column.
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
    arrivedAt: ago(12),
    waitingMinutes: 12,
    timerState: 'on_time',
    stage: zone ? 'triaged' : 'registered',
    version: 1,
    ...o,
  };
}

async function board(page: Page) {
  const api = new FakeApi(sessionFor('Doctor', 'Dr Test Doctor'));
  api.board = [
    item('031', 'yellow', { triagedByName: 'Asha R', triagedByRole: 'Nurse' }),
    item('032', 'red', { triagedByName: 'Dr Anil K', triagedByRole: 'Doctor' }),
    // The site cannot name the author: the role still shows.
    item('033', 'green', { triagedByName: null, triagedByRole: 'Nurse' }),
    item('034', null),
  ];
  await api.attach(page);
  await signIn(page);
  await expect(page.getByTestId('board-row')).toHaveCount(4);
}

const row = (page: Page, token: string) => page.getByTestId('board-row').filter({ hasText: token });

test.describe('S5 board: who triaged', () => {
  test('each triaged row names who triaged and their role; an untriaged row names nobody', async ({
    page,
  }) => {
    await board(page);
    const nurse = row(page, '031').getByTestId('triaged-by');
    await expect(nurse).toHaveText('by Nurse Asha R');
    await expect(nurse).toHaveAccessibleName('Triaged by Nurse Asha R');
    await expect(row(page, '032').getByTestId('triaged-by')).toHaveText('by Dr Anil K');
    await expect(row(page, '032').getByTestId('triaged-by')).toHaveAccessibleName(
      'Triaged by Dr Anil K',
    );
    await expect(row(page, '033').getByTestId('triaged-by')).toHaveAccessibleName(
      'Triaged by a nurse',
    );
    await expect(row(page, '034').getByTestId('triaged-by')).toHaveCount(0);
    // Not a column of its own.
    await expect(page.getByRole('columnheader')).toHaveText([
      'Token',
      'Patient',
      'Wait for doctor',
      'Status',
      'With',
    ]);

    await nurse.hover();
    await expect(page.getByRole('tooltip')).toHaveText('Triaged by Nurse Asha R');
    // The chip is not a way into the patient: the row's own link and click still are.
    await nurse.click();
    await expect(page).toHaveURL(/\/board$/);
  });

  test('the columns view names who triaged on each card', async ({ page }) => {
    await board(page);
    await page.getByRole('button', { name: 'Columns' }).click();
    const card = page.getByTestId('zone-card').filter({ hasText: '031' });
    const who = card.getByTestId('triaged-by');
    await expect(who).toHaveText('by Nurse Asha R');
    await expect(who).toHaveAccessibleName('Triaged by Nurse Asha R');
    // Above the card's full-card link: a hover or tap shows the sentence, it does not open the patient.
    await who.hover();
    await expect(page.getByRole('tooltip')).toHaveText('Triaged by Nurse Asha R');
    await who.click();
    await expect(page).toHaveURL(/\/board$/);
  });

  test('a narrow board keeps the complaint and shows who triaged as an icon that still names them', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    await board(page);
    const who = row(page, '031').getByTestId('triaged-by');
    await expect(who).toBeVisible();
    await expect(who.getByText('by Nurse Asha R')).toBeHidden();
    await expect(who).toHaveAccessibleName('Triaged by Nurse Asha R');
    await who.click();
    await expect(page.getByRole('tooltip')).toHaveText('Triaged by Nurse Asha R');
    await expect(page).toHaveURL(/\/board$/);
  });
});
