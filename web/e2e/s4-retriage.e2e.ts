import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { fakeApiFor, signIn } from './fake-api';

const MIN = 60_000;

function item(token: string, zone: string, dueInMin: number, now: number) {
  return {
    arrivalId: randomUUID(),
    token,
    zone,
    status: 'waiting',
    stage: 'triaged',
    nextRetriageDueAt: new Date(now + dueInMin * MIN).toISOString(),
    // The server's own state is ignored: the tablet works it out from the due time (review S12).
    timerState: 'on_time',
  };
}

test.describe('S4 re-triage list', () => {
  test('shows the most overdue first and counts on from the due times on the tablet', async ({
    page,
  }) => {
    const now = Date.now();
    await page.clock.install({ time: now });
    const api = await fakeApiFor(page, 'Nurse');
    api.retriage = [
      item('012', 'red', 3, now),
      item('011', 'green', -20, now),
      item('013', 'yellow', -2, now),
      item('014', 'green', 30, now),
    ];
    await signIn(page);

    const rows = page.getByTestId('retriage-row');
    await expect(rows).toHaveCount(4);
    await expect(rows.nth(0)).toContainText('011');
    await expect(rows.nth(0)).toHaveAttribute('data-timer', 'critical');
    await expect(rows.nth(1)).toContainText('013');
    await expect(rows.nth(1)).toHaveAttribute('data-timer', 'overdue');
    await expect(rows.nth(2)).toContainText('012');
    await expect(rows.nth(2)).toHaveAttribute('data-timer', 'due-soon');
    await expect(rows.nth(3)).toContainText('014');
    await expect(rows.nth(3)).toHaveAttribute('data-timer', 'on-time');

    // The filter drops only the on-time patient; every overdue one stays in view.
    await page.getByRole('tab', { name: /Due and overdue/ }).click();
    await expect(rows).toHaveCount(3);
    await expect(rows.filter({ hasText: '014' })).toHaveCount(0);
    await expect(rows.filter({ hasText: '011' })).toBeVisible();
    await expect(rows.filter({ hasText: '013' })).toBeVisible();

    await page.clock.fastForward(4 * MIN);
    await expect(rows.filter({ hasText: '012' })).toHaveAttribute('data-timer', 'overdue');
  });

  test('a failed refresh is an error, not an empty list', async ({ page }) => {
    const api = await fakeApiFor(page, 'Nurse');
    api.answers.set('GET /board/retriage', () => ({
      status: 500,
      body: { status: 500, code: 'boom' },
    }));
    await signIn(page);
    await expect(
      page.getByRole('alert').filter({ hasText: "Can't refresh the re-triage list" }),
    ).toBeVisible();
    await expect(page.getByText('Nobody is due for re-triage')).toHaveCount(0);
  });

  test('an empty list says so', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await expect(page.getByText('Nobody is due for re-triage')).toBeVisible();
  });

  test('tapping a due patient opens the re-triage for that arrival', async ({ page }) => {
    const now = Date.now();
    const api = await fakeApiFor(page, 'Nurse');
    const due = item('013', 'yellow', -2, now);
    api.retriage = [due];
    await signIn(page);
    await page.getByTestId('retriage-row').filter({ hasText: '013' }).click();
    await expect(page.getByRole('heading', { name: 'Re-triage · token 013' })).toBeVisible();
    await expect(page.getByText("isn't on this tablet")).toHaveCount(0);
    await page.getByLabel('Age', { exact: true }).fill('45');
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await page.getByLabel('Temperature (°C)', { exact: true }).fill('37');
    await page.getByRole('button', { name: 'Save triage' }).click();
    await page.getByRole('button', { name: 'Yes, this patient' }).click();
    await expect.poll(() => api.sent('POST', `/arrivals/${due.arrivalId}/triages`).length).toBe(1);
    expect(api.sent('POST', `/arrivals/${due.arrivalId}/triages`)[0].body).toMatchObject({
      stubToken: null,
    });
  });
});
