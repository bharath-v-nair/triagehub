import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';
import { ago, inMin, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/** Committed with the PR when run with SCREENSHOTS=1. */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/${name}-${test.info().project.name}.png` })
    : Promise.resolve();

/**
 * ADR 0026 on the workstation: calls are counted; after 3 the board says "presumed left" and the patient view asks for a
 * hall check (still here / confirm left); the over-24-h group marks a patient left in one tap behind a confirm step.
 */
const DAY = 24 * 60;

function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: 'Fever',
    zone,
    arrivedAt: ago(70),
    waitingMinutes: 70,
    timerState: 'on_time',
    nextRetriageDueAt: inMin(20),
    stage: zone ? 'triaged' : 'registered',
    status: 'waiting',
    version: 1,
    calls: 0,
    presumedLeft: false,
    ...o,
  };
}

function detail(i: ReturnType<typeof item>, calls: Record<string, unknown>) {
  return {
    arrivalId: i.arrivalId,
    token: i.token,
    patientLabel: i.displayName,
    arrivedAt: i.arrivedAt,
    status: 'waiting',
    currentZone: i.zone,
    nextRetriageDueAt: inMin(20),
    version: 1,
    patient: { name: i.displayName, sex: 'female', ageYears: 40, uhid: null },
    firstDoctorAt: null,
    flags: { pregnant: false, drugAllergy: false, mlc: 'none', unknownPatient: false },
    triages: [],
    assessments: [],
    treatments: [],
    mlcEvents: [],
    disposition: null,
    leftEdAt: null,
    leftEdKind: null,
    calls: { unanswered: 0, lastCalledAt: null, presumedLeft: false, callable: true, ...calls },
    ehealthLink: null,
  };
}

async function nurse(page: Page, board: ReturnType<typeof item>[]) {
  const api = new FakeApi(sessionFor('Nurse', 'Nurse Test'));
  api.board = board;
  await api.attach(page);
  await signIn(page);
  // A nurse lands on triage; the board is one route away (the session survives the reload, as in s5-board).
  await expect(page).toHaveURL(/\/triage$/);
  return api;
}

test.describe('S5: left without being seen (ADR 0026)', () => {
  test('3 unanswered calls: the row says presumed left and stays in its zone; the view asks for a hall check', async ({
    page,
  }) => {
    const p = item('104', 'yellow', {
      calls: 3,
      presumedLeft: true,
      arrivedAt: ago(10),
      waitingMinutes: 10,
    });
    // Fail safe: a patient past the zone target still shows the alarm first; "presumed left" never hides it.
    const late = item('106', 'yellow', { calls: 3, presumedLeft: true });
    const api = await nurse(page, [
      p,
      late,
      item('105', 'yellow', { calls: 1, arrivedAt: ago(5), waitingMinutes: 5 }),
    ]);
    api.details.set(
      p.arrivalId,
      detail(p, { unanswered: 3, lastCalledAt: ago(2), presumedLeft: true }),
    );
    await page.goto('/board');

    const row = page.getByTestId('board-row').filter({ hasText: '104' });
    await expect(row).toContainText('Presumed left');
    await expect(page.getByTestId('board-row').filter({ hasText: '106' })).toContainText(
      'min over',
    );
    await expect(page.getByTestId('board-row').filter({ hasText: '105' })).toContainText(
      'Called 1×',
    );
    await shot(page, 'w10-board-presumed-left');

    await page.goto(`/board/${p.arrivalId}`);
    const panel = page.getByTestId('presumed-left');
    // The hall check sits lower on the page: the top line says so and takes the nurse there.
    await page.getByTestId('pv-presumed-left').click();
    await expect(page.locator('#call-t')).toBeFocused();
    await expect(panel).toContainText('Presumed left · check the waiting area');
    await expect(panel).toBeInViewport();
    await shot(page, 'w10-patient-presumed-left');
    await panel.getByRole('button', { name: 'Still here' }).click();
    await expect
      .poll(() => api.sent('POST', `/arrivals/${p.arrivalId}/calls`).map((r) => r.body?.['action']))
      .toEqual(['still_here']);

    await panel.getByRole('button', { name: 'Confirm left…' }).click();
    const confirm = page.getByRole('group', { name: /Confirm: left without being seen/ });
    await expect(confirm).toContainText('Confirm: left without being seen · token 104');
    await shot(page, 'w10-patient-confirm-left');
    await confirm.getByRole('button', { name: 'Confirm left' }).click();
    await expect.poll(() => api.sent('POST', `/arrivals/${p.arrivalId}/lwbs`).length).toBe(1);
  });

  test('a patient not yet presumed left gets a Call button that counts', async ({ page }) => {
    const p = item('110', 'green');
    const api = await nurse(page, [p]);
    api.details.set(p.arrivalId, detail(p, {}));
    await page.goto(`/board/${p.arrivalId}`);

    await expect(page.getByTestId('call-count')).toContainText('Not called yet');
    await page.getByRole('button', { name: 'Call token 110' }).click();
    await expect
      .poll(() => api.sent('POST', `/arrivals/${p.arrivalId}/calls`).map((r) => r.body?.['action']))
      .toEqual(['called']);
  });

  test('the over-24-h group marks a patient left in one tap behind a confirm step', async ({
    page,
  }) => {
    const stale = item('090', 'yellow', {
      arrivedAt: ago(3 * DAY),
      timerState: 'overdue',
      nextRetriageDueAt: ago(3 * DAY - 30),
    });
    const seen = item('091', 'green', {
      arrivedAt: ago(2 * DAY),
      status: 'in_treatment',
      stage: 'seen',
      timerState: 'overdue',
      nextRetriageDueAt: ago(2 * DAY - 30),
    });
    const api = await nurse(page, [stale, seen, item('041', 'yellow')]);
    await page.goto('/board');

    const group = page.getByTestId('stuck-group');
    await group.getByText('Open over 24 h: check if still here').click();
    const row = page.getByTestId('stuck-row').filter({ hasText: '090' });
    await expect(page.getByTestId('stuck-row').filter({ hasText: '091' })).toContainText(
      'the doctor records it',
    );
    await row.getByTestId('mark-left').click();
    expect(api.sent('POST', `/arrivals/${stale.arrivalId}/lwbs`)).toHaveLength(0);
    await expect(row).toContainText(/Has 090 \(\d+ \w+\) left\?/);
    await shot(page, 'w10-board-mark-left');
    await row.getByTestId('mark-left-confirm').click();
    await expect(row.getByTestId('marked-left')).toBeVisible();
    await expect.poll(() => api.sent('POST', `/arrivals/${stale.arrivalId}/lwbs`).length).toBe(1);
  });
});
