import { randomUUID } from 'node:crypto';
import { expect, test } from '@playwright/test';
import { type FakeApi, fakeApiFor, signIn } from './fake-api';

const MIN = 60_000;

/** An open arrival as GET /board lists it: triaged when it has a zone, with its re-triage due time. */
function item(token: string, zone: string | null, dueInMin: number | null, now: number) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 45,
    sex: 'male',
    mainComplaint: null,
    zone,
    arrivedAt: new Date(now - 30 * MIN).toISOString(),
    waitingMinutes: 30,
    status: 'waiting',
    stage: zone ? 'triaged' : 'registered',
    nextRetriageDueAt: dueInMin === null ? null : new Date(now + dueInMin * MIN).toISOString(),
    // The server's own state is ignored: the tablet works it out from the due time (review S12).
    timerState: 'on_time',
    version: 1,
  };
}

function serve(api: FakeApi, items: ReturnType<typeof item>[]): void {
  api.board = items;
  api.retriage = items
    .filter((i) => i.nextRetriageDueAt)
    .map((i) => ({
      arrivalId: i.arrivalId,
      token: i.token,
      zone: i.zone,
      nextRetriageDueAt: i.nextRetriageDueAt,
    }));
}

test.describe('S4 re-triage list', () => {
  test('groups Not triaged → Red → Yellow → Green, most urgent first, and counts on the tablet', async ({
    page,
  }) => {
    const now = Date.now();
    await page.clock.install({ time: now });
    const api = await fakeApiFor(page, 'Nurse');
    serve(api, [
      item('012', 'red', 3, now),
      item('014', 'green', 30, now),
      item('011', 'green', -20, now),
      item('013', 'yellow', -2, now),
      item('020', null, null, now),
    ]);
    await signIn(page);

    const rows = page.getByTestId('retriage-row');
    await expect(rows).toHaveCount(5);
    const expected = [
      ['020', 'awaiting'],
      ['012', 'due-soon'],
      ['013', 'overdue'],
      ['011', 'critical'],
      ['014', 'on-time'],
    ];
    for (const [i, [token, timer]] of expected.entries()) {
      await expect(rows.nth(i)).toContainText(token);
      await expect(rows.nth(i)).toHaveAttribute('data-timer', timer);
    }
    // The desk's patient shows with name, sex and age, waiting for a first triage (B2, B3).
    await expect(rows.nth(0)).toContainText('Synthetic patient 020');
    await expect(rows.nth(0)).toContainText('M 45');
    await expect(rows.nth(0)).toContainText('waiting 30 min');
    await expect(rows.nth(3)).toContainText('critical · overdue 20 min');

    // The filter drops only the on-time re-triage; every overdue one and the first triage stay in view.
    await page.getByRole('tab', { name: /Due and overdue/ }).click();
    await expect(rows).toHaveCount(4);
    await expect(rows.filter({ hasText: '014' })).toHaveCount(0);
    await expect(rows.filter({ hasText: '020' })).toBeVisible();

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
      page.getByRole('alert').filter({ hasText: "Can't refresh the list" }),
    ).toBeVisible();
    await expect(page.getByText('Nobody waiting')).toHaveCount(0);
  });

  test('an empty list says so', async ({ page }) => {
    await fakeApiFor(page, 'Nurse');
    await signIn(page);
    await expect(
      page.getByText('Nobody waiting. New arrivals from the desk appear here.'),
    ).toBeVisible();
  });

  test('tapping a due patient opens the re-triage for that arrival', async ({ page }) => {
    const now = Date.now();
    const api = await fakeApiFor(page, 'Nurse');
    const due = item('013', 'yellow', -2, now);
    serve(api, [due]);
    await signIn(page);
    await page.getByTestId('retriage-row').filter({ hasText: '013' }).click();
    await expect(page.getByRole('heading', { name: /Re-triage · token 013/ })).toBeVisible();
    await expect(page.getByText("isn't on this tablet")).toHaveCount(0);
    // Age and sex come from the desk.
    await expect(page.getByLabel('Age', { exact: true })).toHaveCount(0);
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await page.getByLabel('Temperature (°F)', { exact: true }).fill('98.6');
    await page.getByRole('button', { name: /^Confirm/ }).click();
    await page.getByRole('button', { name: /^Yes, save triage/ }).click();
    await expect.poll(() => api.sent('POST', `/arrivals/${due.arrivalId}/triages`).length).toBe(1);
    expect(api.sent('POST', `/arrivals/${due.arrivalId}/triages`)[0].body).toMatchObject({
      stubToken: null,
      inputs: { ageMonths: 540, sex: 'male' },
    });
  });
});
