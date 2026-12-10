import { randomUUID } from 'node:crypto';
import { type Locator, type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, TEST_PIN, collectConsole, outbox, sessionFor, signIn } from './fake-api';
import { ago, inMin, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/** Committed with the PR when run with SCREENSHOTS=1 (plan step 1.9). */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/${name}-${test.info().project.name}.png` })
    : Promise.resolve();

const tokens = (rows: Locator) =>
  rows.evaluateAll((els) => els.map((e) => e.querySelector('.tok')?.textContent?.trim() ?? ''));

function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: 'Fever',
    zone,
    arrivedAt: ago(25),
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
    nextRetriageDueAt: inMin(20),
    version: 1,
    patient: { name: i.displayName, sex: 'female', ageYears: 40, uhid: null },
    firstDoctorAt: null,
    flags: { pregnant: false, drugAllergy: true, mlc: 'possible', unknownPatient: false },
    triages: [
      {
        triageId: randomUUID(),
        performedAt: ago(20),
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
  test('one table grouped by zone, waits against the target, and "my zone" never hides who needs action', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('021', 'green', { arrivedAt: ago(50) }),
      item('022', 'yellow'),
      item('023', 'red'),
      item('024', 'green', { timerState: 'overdue' }),
      item('025', null),
    ];
    await signIn(page);

    const rows = page.getByTestId('board-row');
    await expect(rows).toHaveCount(5);
    expect(await tokens(rows)).toEqual(['025', '023', '022', '021', '024']);
    const heads = page.getByTestId('group-head');
    await expect(heads).toHaveText([
      // Not triaged after 25 min: over the 10 min triage target (ADR 0024 §3).
      /Not triaged\s*1\s*target 10 min\s*1 over target/,
      /Red\s*1\s*target 10 min\s*1 over target/,
      /Yellow\s*1\s*target 30 min/,
      /Green\s*2\s*target 120 min/,
    ]);
    // Red, 25 min: past twice its 10-minute target. One chip; "critical" only in its full sentence, never on screen.
    const red = rows.filter({ hasText: '023' });
    const chip = red.getByTestId('status-chip');
    await expect(chip).toHaveText('15 min over');
    await expect(chip).toHaveAccessibleDescription(
      'Critical: Waiting 25 min for a doctor, 15 min over the Red target (10 min).',
    );
    expect(await red.innerText()).not.toMatch(/critical/i);
    await chip.hover();
    await expect(page.getByRole('tooltip')).toContainText('15 min over the Red target');
    await expect(rows.filter({ hasText: '024' }).getByTestId('status-chip')).toHaveText(
      'Re-triage overdue',
    );
    // Only rows that need action now pulse, and not at all under reduced motion.
    await expect(red).toHaveAttribute('data-act', 'true');
    await expect(rows.filter({ hasText: '024' })).not.toHaveAttribute('data-act');
    const ring = () => chip.evaluate((b) => getComputedStyle(b, '::after').animationName);
    expect(await ring()).not.toBe('none');
    await page.emulateMedia({ reducedMotion: 'reduce' });
    expect(await ring()).toBe('none');
    await page.emulateMedia({ reducedMotion: null });
    // The legend lives behind the Key button.
    await expect(page.getByText('bar fills')).toHaveCount(0);
    await page.getByRole('button', { name: 'Key' }).click();
    await expect(page.getByRole('dialog', { name: 'Board key' })).toContainText(
      'The doctor who has the patient',
    );
    await page.keyboard.press('Escape');
    await expect(page.getByRole('dialog', { name: 'Board key' })).toBeHidden();
    const needs = page.getByTestId('needs-row');
    await expect(needs).toHaveCount(1);
    await expect(needs.first()).toContainText('023');
    await expect(needs.first()).toContainText('See now');
    await shot(page, 's5-board');

    await page.getByRole('button', { name: /^Yellow/ }).click();
    await expect(rows).toHaveCount(1);
    await expect(rows.first()).toContainText('022');
    await expect(needs).toHaveCount(1);
    await expect(page.getByTestId('outside-filter')).toContainText(
      // 023 (Red), 024 (re-triage overdue) and 025 (triage overdue, ADR 0024 §3).
      '3 outside this filter need action',
    );
    await expect
      .poll(() => page.evaluate(() => document.documentElement.scrollWidth))
      .toBeLessThanOrEqual(page.viewportSize()!.width);
  });

  test('"With" names the doctor who has taken the patient, and the wait stops', async ({
    page,
  }) => {
    const api = await doctor(page);
    const drId = randomUUID();
    api.doctors = [{ staffId: drId, displayName: 'Dr Priya V' }];
    api.board = [
      item('031', 'yellow', { responsibleDoctorId: drId, stage: 'seen', status: 'in_treatment' }),
      item('032', 'yellow'),
    ];
    await signIn(page);
    const seen = page.getByTestId('board-row').filter({ hasText: '031' });
    await expect(seen).toContainText('Dr Priya V');
    // The wait has stopped: no minutes, the doctor's name says why.
    await expect(seen.locator('th-wait')).toHaveCount(0);
    await expect(page.getByTestId('board-row').filter({ hasText: '032' })).not.toContainText('Dr');
    // Seen patients sort after those still waiting.
    expect(await tokens(page.getByTestId('board-row'))).toEqual(['032', '031']);
  });

  test('nurse vs rules: pinned, labelled both ways, first in its group and timed against the rules zone', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('042', 'green', { arrivedAt: ago(60) }),
      item('041', 'green', {
        arrivedAt: ago(13),
        alert: {
          triageId: randomUUID(),
          reasons: ['more_urgent'],
          confirmedZone: 'green',
          serverZone: 'red',
        },
      }),
    ];
    await signIn(page);
    const needs = page.getByTestId('needs-row');
    await expect(needs).toHaveCount(1);
    await expect(needs.first()).toContainText(/Nurse chose\s*Green\s*Rules say\s*Red/);
    expect(await tokens(page.getByTestId('board-row'))).toEqual(['041', '042']);
    const row = page.getByTestId('board-row').filter({ hasText: '041' });
    await expect(row.getByTestId('status-chip')).toHaveText(/Rules: Red\s*\+1/);
    await expect(row.getByTestId('status-chip')).toHaveAccessibleDescription(
      /Triaged Green; the rules say Red\. Review the zone\..*3 min over the Red target/,
    );
  });

  test('a nurse who lowered Red: the row stays Red, pinned with what the nurse chose (ADR 0023)', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('045', 'red', {
        arrivedAt: ago(4),
        alert: {
          triageId: randomUUID(),
          reasons: ['red_lowered_without_doctor'],
          confirmedZone: 'green',
          serverZone: 'red',
        },
      }),
    ];
    await signIn(page);
    const needs = page.getByTestId('needs-row');
    await expect(needs).toHaveCount(1);
    await expect(needs.first()).toContainText(/Nurse chose\s*Green\s*Rules say\s*Red/);
    const row = page.getByTestId('board-row').filter({ hasText: '045' });
    await expect(row.getByTestId('status-chip')).toHaveText(/Nurse chose Green/);
    await expect(row.getByTestId('status-chip')).toHaveAccessibleDescription(
      /Only a doctor can lower Red: review the zone\./,
    );
    await shot(page, 's5-board-red-lowered');
  });

  test('"no signs of life" is pinned first, counted in All and kept out of the zone groups', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('052', 'red'),
      item('051', null, { status: 'awaiting_death_confirmation', mainComplaint: null }),
    ];
    await signIn(page);
    const needs = page.getByTestId('needs-row');
    await expect(needs).toHaveCount(2);
    await expect(needs.first()).toContainText('051');
    await expect(needs.first()).toContainText('No signs of life · doctor now');
    await expect(page.getByTestId('board-row')).toHaveCount(1);
    await expect(page.getByRole('button', { name: /^All/ })).toContainText('2');
  });

  test('a doctor can switch this workstation to zone columns; "+N more" never hides who needs action', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('071', 'red', { arrivedAt: ago(2) }),
      item('072', 'red', { arrivedAt: ago(3) }),
      item('073', 'yellow', {
        arrivedAt: ago(41),
        nextRetriageDueAt: ago(8),
        timerState: 'overdue',
      }),
      ...Array.from({ length: 24 }, (_, i) =>
        item(String(100 + i), 'green', { arrivedAt: ago(5 + i) }),
      ),
    ];
    await signIn(page);
    await page.getByRole('button', { name: 'Columns' }).click();
    await expect(page.getByRole('button', { name: 'Columns' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    const red = page.getByRole('region', { name: /^Red/ });
    const green = page.getByRole('region', { name: /^Green/ });
    await expect(red.getByTestId('zone-card')).toHaveCount(2);
    // A card's chip shows the most urgent item and counts the rest; every sentence is in its description.
    const late = page
      .getByTestId('zone-card')
      .filter({ hasText: '073' })
      .getByTestId('status-chip');
    await expect(late).toHaveText(/11 min over\s*\+1/);
    await expect(late).toHaveAccessibleDescription(
      /11 min over the Yellow target.*Re-triage overdue by 8 min\./,
    );
    await expect(page.getByTestId('board-row')).toHaveCount(0);
    const more = green.getByTestId('zone-more');
    await expect(more).toBeVisible();
    await expect(more).toHaveText(/\+\d+ more: /);
    const hidden = Number(/\+(\d+)/.exec((await more.textContent()) ?? '')![1]);
    await expect(green.getByTestId('zone-card')).toHaveCount(24 - hidden);
    await shot(page, 's5-columns');
    expect(await page.evaluate(() => document.documentElement.scrollWidth)).toBeLessThanOrEqual(
      page.viewportSize()!.width,
    );

    await more.click();
    await expect(green.getByTestId('zone-card')).toHaveCount(24);

    // Kept for this doctor on this workstation.
    await page.reload();
    await expect(page.getByRole('button', { name: 'Columns' })).toHaveAttribute(
      'aria-pressed',
      'true',
    );
    await page.getByRole('button', { name: 'Table' }).click();
    await expect(page.getByTestId('board-row')).toHaveCount(27);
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
    await expect(page.getByTestId('needs-row')).toHaveCount(0);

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
    await expect(page.getByTestId('needs-row').filter({ hasText: '031' })).toContainText(
      /Rules say\s*Red/,
      { timeout: 2_000 },
    );
  });

  test('a board opened after any other triage alert still pins the patient from GET /board', async ({
    page,
  }) => {
    const api = await doctor(page);
    api.board = [
      item('041', 'green', {
        alert: {
          triageId: randomUUID(),
          reasons: ['stale_rule_version'],
          confirmedZone: 'green',
          serverZone: 'green',
        },
      }),
      item('042', 'green', { alert: null }),
    ];
    await signIn(page);

    await expect(page.getByTestId('board-row')).toHaveCount(2);
    const needs = page.getByTestId('needs-row');
    await expect(needs).toHaveCount(1);
    await expect(needs.filter({ hasText: '041' })).toContainText('Check the triage');
    await expect(needs.filter({ hasText: '041' })).toContainText('old rule version');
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
    await startClock(other);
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
    const started = performance.now();
    await page.getByRole('button', { name: 'Record: Discharged' }).click();
    await expect(other.getByTestId('board-row').filter({ hasText: '041' })).toHaveCount(0, {
      timeout: 2_000,
    });
    expect(performance.now() - started).toBeLessThanOrEqual(2_000);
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
        givenAt: ago(5),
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
    await page.getByRole('button', { name: /^I'm taking this patient/ }).click();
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

    // Death sits apart from the other outcomes and always takes its own confirmation, naming the token.
    await expect(page.getByRole('radio', { name: 'Died in ED' })).toHaveCount(0);
    await page
      .getByRole('group', { name: 'Death' })
      .getByRole('button', { name: 'Died in ED' })
      .click();
    await expect(page.getByRole('alertdialog')).toContainText('Confirm: Died in ED · token 051');
    expect(api.sent('POST', path('/disposition'))).toHaveLength(0);
    await page.getByRole('button', { name: 'Go back' }).click();
    await expect(page.getByRole('alertdialog')).toHaveCount(0);
    await page
      .getByRole('group', { name: 'Death' })
      .getByRole('button', { name: 'Died in ED' })
      .click();
    // The doctor's own PIN again (ADR 0027 §2): a wrong one records nothing; the PIN never goes into the queued command.
    await expect(page.getByLabel('Your PIN, to record this death')).toBeFocused();
    await page.keyboard.type('1111');
    await page.getByRole('button', { name: 'Confirm Died in ED' }).click();
    await expect(page.getByRole('alert').filter({ hasText: 'PIN not accepted' })).toBeVisible();
    expect(api.sent('POST', path('/disposition'))).toHaveLength(0);
    await shot(page, 's5-death-pin');
    await page.getByLabel('Your PIN, to record this death').fill(TEST_PIN);
    await page.getByRole('button', { name: 'Confirm Died in ED' }).click();
    await expect.poll(() => api.sent('POST', path('/disposition')).length).toBe(1);
    expect(api.sent('POST', path('/disposition'))[0].body).toMatchObject({ kind: 'died_in_ed' });
    expect(JSON.stringify(api.sent('POST', path('/disposition'))[0].body)).not.toContain(TEST_PIN);
    expect(api.sent('POST', '/session/confirm-pin')).toHaveLength(2);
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

  test('the header shows who has the patient, the wait against the target and a rules-say-more-urgent triage', async ({
    page,
  }) => {
    const api = await doctor(page);
    const drId = randomUUID();
    api.doctors = [{ staffId: drId, displayName: 'Dr Priya V' }];
    const g = item('071', 'green', { arrivedAt: ago(12) });
    const seen = item('072', 'yellow');
    api.board = [g, seen];
    const d = detail(g);
    d.triages[0] = {
      ...d.triages[0],
      moreUrgent: true,
      suggestedZone: 'red',
      serverZone: 'red',
      inputs: {
        ...d.triages[0].inputs,
        otherComplaint: 'Abdominal pain',
        complaints: ['vomiting'],
        drugAllergy: 'Penicillin',
      },
    } as never;
    api.details.set(g.arrivalId, d);
    api.details.set(seen.arrivalId, {
      ...detail(seen),
      status: 'in_treatment',
      firstDoctorAt: ago(5),
      responsibleDoctorId: drId,
    });
    await signIn(page);

    await page.getByRole('link', { name: 'Open 071' }).click();
    const head = page.getByTestId('pv-head');
    // Measured against the rules' Red target (10 min), not Green's.
    await expect(head).toContainText('2 min over Red target');
    await expect(page.getByTestId('pv-complaint')).toHaveText('Abdominal pain · Vomiting');
    await expect(page.getByTestId('pv-allergy')).toHaveText('Drug allergy: Penicillin');
    await expect(page.getByText(/Nurse chose\s*Green\s*Rules say\s*Red/).first()).toBeVisible();
    await expect(page.getByRole('button', { name: /^I'm taking this patient/ })).toBeVisible();

    await page.goto(`/board/${seen.arrivalId}`);
    await expect(page.getByTestId('pv-head')).toContainText('With Dr Priya V');
    await expect(page.getByRole('button', { name: /^I'm taking this patient/ })).toHaveCount(0);
  });

  test('a nurse who lowered Red: Red in the header and history, with what the nurse chose (ADR 0023)', async ({
    page,
  }) => {
    const api = await doctor(page);
    const r = item('076', 'red');
    api.board = [r];
    const d = detail(r);
    const lowered = {
      ...d.triages[0],
      confirmedZone: 'green',
      boardZone: 'red',
      suggestedZone: 'red',
      overrideReasonCode: 'wrong_reading',
      validationFlags: ['red_lowered_without_doctor'],
    };
    d.triages = [
      { ...lowered, triageId: randomUUID(), performedAt: ago(5) },
      { ...lowered, triageId: randomUUID(), performedAt: ago(30) },
    ] as never;
    api.details.set(r.arrivalId, d);
    await signIn(page);

    await page.getByRole('link', { name: 'Open 076' }).first().click();
    await expect(page.getByTestId('pv-head')).toContainText(
      /Nurse chose\s*Green\s*Rules say\s*Red/,
    );
    const lowerRed = page.getByTestId('pv-lowered-red');
    await expect(lowerRed).toHaveText(
      'Nurse chose Green · reason: wrong reading · kept Red: only a doctor can lower Red',
    );
    // Said once: not again as a raw check.
    await expect(page.getByText('Red lowered without doctor')).toHaveCount(0);
    await page.getByRole('button', { name: /Earlier triages/ }).click();
    await expect(page.locator('#pv-earlier')).toContainText('Nurse chose Green · kept Red');
    await shot(page, 's5-patient-red-lowered');
  });

  test('"no signs of life" shows the outlined marker, never a zone', async ({ page }) => {
    const api = await doctor(page);
    const n = item('081', null, { status: 'awaiting_death_confirmation' });
    api.board = [n];
    api.details.set(n.arrivalId, {
      ...detail(n),
      status: 'awaiting_death_confirmation',
      currentZone: null,
      triages: [],
    });
    await signIn(page);
    await page.getByRole('link', { name: 'Open 081' }).click();
    await expect(page.getByTestId('pv-head')).toContainText('No signs of life · doctor now');
    await expect(page.getByTestId('pv-head')).not.toContainText('Not triaged');
  });

  test('readings follow A → E, abnormal values say so in words, and the triage names who did it', async ({
    page,
  }) => {
    const api = await doctor(page);
    const r = item('091', 'red');
    api.board = [r];
    const d = detail(r);
    d.triages[0] = {
      ...d.triages[0],
      triagedByName: 'Anil K',
      triagedByRole: 'Doctor',
      inputs: { airway: 'patent', respiratoryRate: 32, spo2: 86, heartRate: 128, avpu: 'voice' },
    } as never;
    api.details.set(r.arrivalId, d);
    await signIn(page);
    await expect(page).toHaveURL(/\/board$/);
    await page.goto(`/board/${r.arrivalId}`);

    await expect(page.getByTestId('triaged-by')).toHaveText('Triaged by Dr Anil K');
    const groups = page.getByTestId('readings').locator('.vg-t');
    await expect(groups).toHaveText([
      'Airway',
      'Breathing',
      'Circulation',
      'Disability',
      'Exposure',
    ]);
    const spo2 = page.getByRole('listitem').filter({ hasText: 'SpO₂' });
    await expect(spo2).toContainText('Abnormal');
    // Codes read as words, never the stored code.
    await expect(page.getByRole('list', { name: 'Disability' })).toContainText('Responds to voice');
    await expect(page.getByRole('list', { name: 'Exposure' })).toContainText('Not recorded');
    await shot(page, 's5-patient-critical');
  });

  test('nurse sees no disposition control', async ({ page }) => {
    const api = new FakeApi(sessionFor('Nurse', 'Asha R'));
    await api.attach(page);
    const y = item('095', 'yellow');
    api.board = [y];
    const d = detail(y);
    d.triages[0] = { ...d.triages[0], triagedByName: 'Asha R', triagedByRole: 'Nurse' } as never;
    api.details.set(y.arrivalId, d);
    await signIn(page);
    // A nurse lands on triage (ADR 0022 §5) and opens the patient from the board.
    await expect(page).toHaveURL(/\/triage$/);
    await page.goto(`/board/${y.arrivalId}`);

    await expect(page.getByRole('heading', { name: 'Disposition', exact: true })).toBeVisible();
    await expect(page.getByTestId('triaged-by')).toHaveText('Triaged by Nurse Asha R');
    await expect(page.getByRole('radiogroup', { name: 'Disposition' })).toHaveCount(0);
    await expect(page.getByRole('group', { name: 'Death' })).toHaveCount(0);
    for (const name of [
      'Died in ED',
      'Brought dead',
      'Confirm MLC',
      'Clear MLC',
      'Write assessment',
    ])
      await expect(page.getByRole('button', { name })).toHaveCount(0);
    await expect(page.getByText('Not recorded yet · doctor records this')).toBeVisible();
    // What a nurse may do stays: record the doctor who saw the patient (ADR 0020 §3).
    await expect(page.getByRole('button', { name: 'Record doctor seen' })).toBeVisible();
    await shot(page, 's5-patient-nurse');
  });
});
