import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, outbox, sessionFor, signIn } from './fake-api';
import { ago, inMin, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * ADR 0022 (step R1, roles): roles decide permissions, the device decides nothing. Nurses and doctors both triage and both
 * use the board and the patient page; each lands on their own home and reaches the other screen from the rail.
 */

function boardItem(token: string, patch: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 50,
    sex: 'male',
    mainComplaint: null,
    zone: null,
    arrivedAt: ago(6),
    waitingMinutes: 6,
    timerState: 'on_time',
    stage: 'registered',
    status: 'waiting',
    nextRetriageDueAt: null,
    version: 1,
    ...patch,
  };
}

async function signedIn(page: Page, role: string, displayName: string, deviceKind: string) {
  const api = new FakeApi({ ...sessionFor(role, displayName), deviceKind });
  await api.attach(page);
  await signIn(page);
  return api;
}

const rail = (page: Page) => page.getByRole('navigation', { name: 'Screens' });

test.describe('Roles decide permissions (ADR 0022)', () => {
  test('a doctor on a tablet triages from the rail, and the list says "Triaged by Dr …"', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    const patient = boardItem('062');
    const api = await signedIn(page, 'Doctor', 'Anil K', 'tablet');
    api.board = [patient];

    // A doctor still lands on the board, with Triage one tap away.
    await expect(page).toHaveURL(/\/board$/);
    await expect(rail(page).getByRole('link')).toHaveText([
      'Triage',
      'Board',
      'Handover',
      'Sync',
      'Training',
      'Timeline',
      'Pilot data',
    ]);
    await rail(page).getByRole('link', { name: 'Triage' }).click();
    await expect(page).toHaveURL(/\/triage$/);

    await page.getByTestId('retriage-row').filter({ hasText: '062' }).click();
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await page.getByLabel('Temperature (°F)', { exact: true }).fill('98.6');
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await page.getByRole('button', { name: /^Confirm/ }).click();
    await page.getByRole('button', { name: /^Yes, save triage/ }).click();

    await expect(
      page.getByRole('status').filter({ hasText: 'Triage saved for token 062' }),
    ).toContainText('Triaged by Dr Anil K');
    await expect
      .poll(async () =>
        (await outbox(page)).filter((e) => e.kind === 'RecordTriage').map((e) => e.status),
      )
      .toEqual(['synced']);

    // The site's list names the author from the board: the server's record of who triaged, in which role.
    api.board = [
      {
        ...patient,
        zone: 'red',
        stage: 'triaged',
        nextRetriageDueAt: inMin(5),
        triagedByName: 'Anil K',
        triagedByRole: 'Doctor',
      },
    ];
    await page.reload();
    await expect(page.getByTestId('retriage-row').filter({ hasText: '062' })).toContainText(
      'Triaged by Dr Anil K',
    );
  });

  test('a nurse lands on triage and opens the board and a patient page', async ({ page }) => {
    const patient = boardItem('041', {
      zone: 'yellow',
      stage: 'triaged',
      mainComplaint: 'Fever',
      triagedByName: 'Asha R',
      triagedByRole: 'Nurse',
    });
    const api = await signedIn(page, 'Nurse', 'Asha R', 'tablet');
    api.board = [patient];
    api.details.set(patient.arrivalId, {
      arrivalId: patient.arrivalId,
      token: patient.token,
      patientLabel: patient.displayName,
      arrivedAt: patient.arrivedAt,
      status: 'waiting',
      currentZone: 'yellow',
      nextRetriageDueAt: inMin(20),
      version: 1,
      patient: { name: patient.displayName, sex: 'male', ageYears: 50, uhid: null },
      firstDoctorAt: null,
      flags: { pregnant: false, drugAllergy: false, mlc: 'none', unknownPatient: false },
      triages: [],
      assessments: [],
      treatments: [],
      mlcEvents: [],
      disposition: null,
      ehealthLink: null,
    });

    await expect(page).toHaveURL(/\/triage$/);
    await expect(rail(page).getByRole('link')).toHaveText(['Triage', 'Board', 'Handover', 'Sync', 'Training']);
    await rail(page).getByRole('link', { name: 'Board' }).click();
    await expect(page).toHaveURL(/\/board$/);
    await expect(page.getByText('No screen for your role')).toHaveCount(0);
    await page.getByRole('link', { name: 'Open 041' }).click();
    await expect(page).toHaveURL(new RegExp(`/board/${patient.arrivalId}$`));
    await expect(page.getByText('No screen for your role')).toHaveCount(0);
    await expect(page.getByText(patient.displayName).first()).toBeVisible();
  });
});
