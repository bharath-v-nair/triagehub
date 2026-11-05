import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, collectConsole, outbox, sessionFor, signIn } from './fake-api';

const MIN = 60_000;
/** Committed with the PR when run with SCREENSHOTS=1 (plan step 1.9). */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/${name}-${test.info().project.name}.png` })
    : Promise.resolve();

function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: 'Fever',
    zone,
    arrivedAt: new Date(Date.now() - 25 * MIN).toISOString(),
    waitingMinutes: 25,
    timerState: 'on_time',
    stage: zone ? 'triaged' : 'registered',
    version: 1,
    ...o,
  };
}

function detail(i: ReturnType<typeof item>) {
  return {
    arrivalId: i.arrivalId,
    token: i.token,
    patientLabel: i.displayName,
    arrivedAt: i.arrivedAt,
    status: 'waiting',
    currentZone: i.zone,
    nextRetriageDueAt: new Date(Date.now() + 20 * MIN).toISOString(),
    version: 1,
    patient: { name: i.displayName, sex: 'female', ageYears: 40, uhid: null },
    firstDoctorAt: null,
    flags: { pregnant: false, drugAllergy: true, mlc: 'possible', unknownPatient: false },
    triages: [
      {
        triageId: randomUUID(),
        performedAt: new Date(Date.now() - 20 * MIN).toISOString(),
        confirmedZone: i.zone,
        suggestedZone: i.zone,
        moreUrgent: false,
        firedRules: ['Fever with headache'],
        validationFlags: [],
        inputs: {
          respiratoryRate: 22,
          spo2: 96,
          heartRate: 104,
          systolicBp: 118,
          temperatureC: 38.39,
          temperatureUnit: 'F',
        },
      },
    ],
    assessments: [],
    treatments: [],
    mlcEvents: [],
    disposition: null,
    ehealthLink: null,
  };
}

async function doctor(page: Page, api?: FakeApi, hub?: FakeHub) {
  const fake = api ?? new FakeApi(sessionFor('Doctor', 'Test Doctor'));
  await fake.attach(page);
  if (hub) await hub.attach(page, fake);
  return fake;
}

test.describe('S5 zone board', () => {
  test('pins Red and overdue patients, and "my zone" never hides them', async ({ page }) => {
    const api = await doctor(page);
    api.board = [
      item('021', 'green', { arrivedAt: new Date(Date.now() - 50 * MIN).toISOString() }),
      item('022', 'yellow'),
      item('023', 'red'),
      item('024', 'green', { timerState: 'overdue' }),
      item('025', null),
    ];
    await signIn(page);

    const rows = page.getByTestId('board-row');
    await expect(rows).toHaveCount(5);
    await expect(rows.nth(0)).toContainText('025');
    await expect(rows.nth(1)).toContainText('023');
    await expect(rows.nth(2)).toContainText('022');
    const urgent = page.getByTestId('attention-row');
    await expect(urgent).toHaveCount(2);
    await expect(urgent.filter({ hasText: '023' })).toContainText('Red, not seen by a doctor');
    await expect(urgent.filter({ hasText: '024' })).toContainText('Re-triage overdue');
    await shot(page, 's5-board');

    await page.getByRole('tab', { name: /^Yellow/ }).click();
    await expect(rows).toHaveCount(1);
    await expect(rows.first()).toContainText('022');
    await expect(urgent).toHaveCount(2);
    await expect(page.getByTestId('urgent-elsewhere')).toContainText(
      '2 patient(s) outside this zone',
    );
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
      .toBeLessThanOrEqual(page.viewportSize()!.width);
  });

  test('a failed load is an error, not an empty board', async ({ page }) => {
    const api = await doctor(page);
    api.answers.set('GET /board', () => ({ status: 500, body: { status: 500, code: 'boom' } }));
    await signIn(page);
    await expect(
      page.getByRole('alert').filter({ hasText: "Can't refresh the board" }),
    ).toBeVisible();
    await expect(page.getByText('No open arrivals')).toHaveCount(0);
  });

  test('a triage alert pushed through the hub pins the patient within 2 s', async ({ page }) => {
    const hub = new FakeHub();
    const api = await doctor(page, undefined, hub);
    const green = item('031', 'green');
    api.board = [green];
    await signIn(page);
    await expect(page.getByTestId('board-row')).toHaveCount(1);
    await expect.poll(() => hub.connected).toBe(1);
    await expect(page.getByTestId('attention-row')).toHaveCount(0);

    hub.push('change', {
      version: 2,
      entity: 'arrival',
      entityId: green.arrivalId,
      type: 'TriageAlert',
      data: {
        arrivalId: green.arrivalId,
        reasons: ['more_urgent'],
        confirmedZone: 'green',
        serverZone: 'red',
      },
    });
    await expect(page.getByTestId('attention-row').filter({ hasText: '031' })).toContainText(
      'Triage alert',
      { timeout: 2_000 },
    );
  });

  test('a board opened after a triage alert still pins the patient from GET /board', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('041', 'green', {
        alert: {
          triageId: randomUUID(),
          reasons: ['more_urgent'],
          confirmedZone: 'green',
          serverZone: 'red',
        },
      }),
      item('042', 'green', { alert: null }),
    ];
    await signIn(page);

    await expect(page.getByTestId('board-row')).toHaveCount(2);
    const urgent = page.getByTestId('attention-row');
    await expect(urgent).toHaveCount(1);
    await expect(urgent.filter({ hasText: '041' })).toContainText(
      'Triage alert: rules more urgent than the zone given',
    );
  });

  test('a disposition in one browser leaves the board in another within 2 s', async ({
    page,
    browser,
  }) => {
    const hub = new FakeHub();
    const api = new FakeApi(sessionFor('Doctor', 'Test Doctor'));
    const y = item('041', 'yellow');
    api.board = [y, item('042', 'green')];
    api.details.set(y.arrivalId, detail(y));
    api.afterCommand = (path) => {
      if (path !== `/arrivals/${y.arrivalId}/disposition`) return;
      api.board = api.board.filter((b) => b['arrivalId'] !== y.arrivalId);
      api.feedVersion++;
      hub.push('change', {
        version: api.feedVersion,
        entity: 'arrival',
        entityId: y.arrivalId,
        type: 'DispositionRecorded',
        data: { arrivalId: y.arrivalId, kind: 'discharged', zone: 'yellow' },
      });
    };
    await doctor(page, api, hub);
    const other = await (await browser.newContext({ viewport: page.viewportSize() })).newPage();
    await doctor(other, api, hub);
    await signIn(page);
    // Both browsers share the fake server's session, so the second opens the app already signed in: the start-up
    // server check takes it from the cached "nobody" to the doctor's board.
    await other.goto('/');
    await expect(other).toHaveURL(/\/board$/);
    await expect(other.getByTestId('board-row')).toHaveCount(2);
    await expect.poll(() => hub.connected).toBe(2);

    await page.getByRole('link', { name: 'Open 041' }).click();
    await page.getByRole('radio', { name: 'Discharged', exact: true }).click();
    const started = Date.now();
    await page.getByRole('button', { name: 'Record disposition' }).click();
    await expect(other.getByTestId('board-row').filter({ hasText: '041' })).toHaveCount(0, {
      timeout: 2_000,
    });
    expect(Date.now() - started).toBeLessThanOrEqual(2_000);
    await other.context().close();
  });
});

test.describe('S5 full patient view (ADR 0017 §4)', () => {
  test('shows every section and sends each write as a signed command', async ({ page }) => {
    const logs = collectConsole(page);
    const api = await doctor(page);
    const y = item('051', 'yellow');
    api.board = [y];
    const d = detail(y);
    const entryId = randomUUID();
    d.treatments = [
      {
        entryId,
        what: 'Paracetamol',
        doseRoute: '1 g PO',
        givenAt: new Date(Date.now() - 5 * MIN).toISOString(),
        givenBy: randomUUID(),
        amendedBy: [],
      },
    ] as never;
    api.details.set(y.arrivalId, d);
    api.previousVisits.set(y.arrivalId, [
      {
        arrivalId: randomUUID(),
        arrivedAt: '2026-08-02T05:00:00Z',
        zone: 'green',
        provisionalDiagnosis: 'Viral fever',
        treatments: [{ what: 'ORS' }],
        disposition: 'discharged',
      },
    ]);
    await signIn(page);
    await page.getByRole('link', { name: 'Open 051' }).click();

    await expect(page.getByRole('heading', { name: 'Synthetic patient 051' })).toBeVisible();
    await expect(page.getByText('UHID pending').first()).toBeVisible();
    await expect(page.getByText('Drug allergy', { exact: true })).toBeVisible();
    for (const h of [
      'Triage',
      'Assessment',
      'Treatment in ED',
      'Previous ED visits',
      'MLC',
      'Disposition',
    ])
      await expect(page.getByRole('heading', { name: h, exact: true })).toBeVisible();
    // Shown in the unit the nurse entered it in, never converted (ADR 0019 §9).
    await expect(page.getByText('101.1 °F')).toBeVisible();
    await expect(page.getByText('Previous visit · 2 Aug 2026')).toBeVisible();
    await shot(page, 's5-patient-view');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      page.viewportSize()!.width,
    );

    const path = (p: string) => `/arrivals/${y.arrivalId}${p}`;
    await page.getByRole('button', { name: 'Mark seen now' }).click();
    await expect.poll(() => api.sent('POST', path('/seen')).length).toBe(1);
    const seen = api.sent('POST', path('/seen'))[0];
    expect(seen.headers['idempotency-key']).toBeTruthy();

    await page.getByRole('button', { name: 'Write assessment' }).click();
    await page.getByRole('button', { name: 'RS NAD' }).click();
    await page.getByLabel('CVS', { exact: true }).fill('S1 S2 heard, tachycardia');
    await page.getByLabel('Provisional diagnosis').fill('Acute febrile illness');
    await page.getByRole('button', { name: 'Save assessment' }).click();
    await expect.poll(() => api.sent('POST', path('/assessments')).length).toBe(1);
    expect(api.sent('POST', path('/assessments'))[0].body).toMatchObject({
      kind: 'medical',
      findings: {
        rs: { nad: true, text: null },
        cvs: { nad: false, text: 'S1 S2 heard, tachycardia' },
      },
      provisionalDiagnosis: 'Acute febrile illness',
      supersedesId: null,
    });

    await page.getByLabel('Given or done').fill('NS 500 ml');
    await page.getByLabel('Dose / route').fill('IV');
    await page.getByRole('button', { name: 'Add entry' }).click();
    await expect.poll(() => api.sent('POST', path('/treatments')).length).toBe(1);

    await page.getByRole('button', { name: 'Amend', exact: true }).click();
    await page.getByRole('button', { name: 'Save amendment' }).click();
    await expect(page.getByText('Say why it is amended')).toBeVisible();
    await page.getByLabel('Reason for the amendment').fill('dose typo');
    await page.getByRole('button', { name: 'Save amendment' }).click();
    await expect
      .poll(() => api.sent('POST', path(`/treatments/${entryId}/amendments`)).length)
      .toBe(1);

    await page.getByRole('button', { name: 'Confirm MLC' }).click();
    await expect.poll(() => api.sent('POST', path('/mlc')).length).toBe(1);
    expect(api.sent('POST', path('/mlc'))[0].body).toMatchObject({ action: 'confirmed' });

    // A death takes a second confirmation.
    await page.getByRole('radio', { name: 'Died in ED' }).click();
    await page.getByRole('button', { name: 'Record disposition' }).click();
    expect(api.sent('POST', path('/disposition'))).toHaveLength(0);
    await page.getByRole('button', { name: 'Confirm Died in ED' }).click();
    await expect.poll(() => api.sent('POST', path('/disposition')).length).toBe(1);
    expect(api.sent('POST', path('/disposition'))[0].body).toMatchObject({ kind: 'died_in_ed' });
    await expect(page.getByTestId('disposition')).toContainText('Died in ED');

    expect(logs.join('\n')).not.toContain('Synthetic patient');
  });

  test('a write made offline shows as not sent yet and stays in the outbox', async ({ page }) => {
    const api = await doctor(page);
    const g = item('061', 'green');
    api.board = [g];
    api.details.set(g.arrivalId, detail(g));
    api.answers.set(`POST /arrivals/${g.arrivalId}/treatments`, () => ({ status: 0 }));
    await signIn(page);
    await page.getByRole('link', { name: 'Open 061' }).click();
    await page.getByLabel('Given or done').fill('O2');
    await page.getByRole('button', { name: 'Add entry' }).click();
    await expect(page.getByTestId('unsent')).toContainText('Treatment entry');
    expect(await outbox(page)).toContainEqual({ kind: 'RecordTreatment', status: 'pending' });
  });
});
