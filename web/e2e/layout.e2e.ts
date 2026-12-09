import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';
import { ago, inMin, startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/** Picks why the phone or address is blank (the chips shown under a blank field). */
const blankBecause = (page: Page, field: 'phone' | 'address', reason: string) =>
  page
    .getByRole('radiogroup', { name: `Why is the ${field} blank?` })
    .getByRole('radio', { name: reason, exact: true })
    .click();

// Layout integrity on every staff screen at the three laptop and desk widths (audit 4 Nov 2026): no sideways scroll, no
// control spilling out of its panel, no two labels or controls on top of each other. Geometry, not pixels, so the
// result is the same on a Mac and on the CI runner.
const WIDTHS = [
  { width: 1280, height: 800 },
  { width: 1440, height: 900 },
  { width: 1920, height: 1080 },
];

interface Problem {
  kind: string;
  what: string;
}

/** Everything that breaks the layout on the current page, described by label text so a failure reads plainly. */
function layoutProblems(page: Page): Promise<Problem[]> {
  return page.evaluate(() => {
    const problems: { kind: string; what: string }[] = [];
    const name = (el: Element) =>
      (
        el.getAttribute('aria-label') ||
        (el.id && document.querySelector(`label[for="${el.id}"]`)?.textContent) ||
        el.textContent ||
        el.tagName
      )
        .trim()
        .slice(0, 40);
    const visible = (el: Element) => {
      const r = el.getBoundingClientRect();
      const s = getComputedStyle(el);
      return r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && s.display !== 'none';
    };

    if (document.documentElement.scrollWidth > window.innerWidth + 1)
      problems.push({
        kind: 'sideways scroll',
        what: `${document.documentElement.scrollWidth} > ${window.innerWidth}`,
      });

    const controls = [
      ...document.querySelectorAll(
        ':is(main, [role="main"]) :is(input, select, textarea, button, label)',
      ),
    ].filter(visible);
    for (const el of controls) {
      const box = el.closest('.panel, .card, form, dialog, [role="dialog"]');
      if (!box || box === el) continue;
      const r = el.getBoundingClientRect();
      const b = box.getBoundingClientRect();
      if (r.left < b.left - 1 || r.right > b.right + 1)
        problems.push({
          kind: 'outside its panel',
          what: `${name(el)} (${Math.round(r.left)}–${Math.round(r.right)} in ${Math.round(b.left)}–${Math.round(b.right)})`,
        });
    }

    // Labels and the controls they name must not cover each other (a label inside its own control's box is fine). A
    // sticky or fixed bar floats over the content by design, so its own controls are left out.
    const floating = (el: Element) => {
      for (let e: Element | null = el; e && e !== document.body; e = e.parentElement)
        if (['sticky', 'fixed'].includes(getComputedStyle(e).position)) return true;
      return false;
    };
    const fields = controls.filter(
      (el) => el.matches('input, select, textarea, label') && !floating(el),
    );
    for (let i = 0; i < fields.length; i++)
      for (let j = i + 1; j < fields.length; j++) {
        const [a, b] = [fields[i], fields[j]];
        if (a.contains(b) || b.contains(a)) continue;
        const ra = a.getBoundingClientRect();
        const rb = b.getBoundingClientRect();
        const w = Math.min(ra.right, rb.right) - Math.max(ra.left, rb.left);
        const h = Math.min(ra.bottom, rb.bottom) - Math.max(ra.top, rb.top);
        if (w > 2 && h > 2) problems.push({ kind: 'overlap', what: `${name(a)} / ${name(b)}` });
      }
    // A table lays out as one: every row as wide as the table (a utility class turning it into a grid breaks this).
    for (const table of [...document.querySelectorAll(':is(main, [role="main"]) table')].filter(
      visible,
    )) {
      const t = table.getBoundingClientRect();
      for (const row of [...table.querySelectorAll('tr')].filter(visible)) {
        const r = row.getBoundingClientRect();
        if (Math.abs(r.width - t.width) > 8)
          problems.push({
            kind: 'table row not table width',
            what: `${name(table)}: ${Math.round(r.width)} vs ${Math.round(t.width)}`,
          });
      }
    }
    return problems;
  });
}

async function expectCleanLayout(page: Page, screen: string): Promise<void> {
  for (const size of WIDTHS) {
    await page.setViewportSize(size);
    await page.waitForTimeout(100);
    expect(await layoutProblems(page), `${screen} at ${size.width}px`).toEqual([]);
  }
}

function boardItem(token: string, zone: string | null) {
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
  };
}

test.describe('layout integrity', () => {
  test('S1 sign-in', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await page.goto('/signin');
    await expect(page.getByRole('button', { name: 'Continue' })).toBeVisible();
    await expectCleanLayout(page, 'S1 sign-in');
  });

  test('S1 set PIN keypad', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await signIn(page, '48');
    await expect(page.getByRole('group', { name: 'PIN keypad' })).toBeVisible();
    await expectCleanLayout(page, 'S1 set PIN');
  });

  test('S2 registration, unknown patient form', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await signIn(page);
    await page.getByRole('button', { name: /Unknown patient/ }).click();
    await expect(page.getByRole('textbox', { name: 'Approximate age' })).toBeVisible();
    await expectCleanLayout(page, 'S2 unknown patient');
  });

  test('S2 registration, new patient form', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await signIn(page);
    await page.getByRole('button', { name: /New patient/ }).click();
    await expect(page.getByLabel('Name', { exact: true })).toBeVisible();
    await expectCleanLayout(page, 'S2 new patient');
  });

  test('S2 registration, registered with the slip preview', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await signIn(page);
    await page.getByRole('button', { name: /Unknown patient/ }).click();
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByRole('textbox', { name: 'Approximate age' }).fill('40');
    await blankBecause(page, 'phone', 'Unconscious');
    await blankBecause(page, 'address', 'Unconscious');
    await page.getByRole('button', { name: /^Register and print/ }).click();
    await expect(page.locator('iframe[title="Token slip preview"]')).toBeVisible();
    await expectCleanLayout(page, 'S2 registered');
  });

  test('S2 registration, no signs of life dialog', async ({ page }) => {
    await new FakeApi(sessionFor('DEO')).attach(page);
    await signIn(page);
    await page.getByRole('button', { name: /No signs of life/ }).click();
    await expect(page.getByRole('dialog')).toBeVisible();
    await expectCleanLayout(page, 'S2 no signs of life');
  });

  test('S3 triage form and S4 list', async ({ page }) => {
    const api = new FakeApi(sessionFor('Nurse'));
    await api.attach(page);
    api.board = [boardItem('040', null), boardItem('041', 'green'), boardItem('042', 'red')];
    await signIn(page);
    await expect(page.getByTestId('retriage-row')).toHaveCount(3);
    await page.getByLabel('Slip token').fill('058');
    await page.getByRole('button', { name: 'Open', exact: true }).click();
    await expect(page.getByRole('region', { name: 'Triage form' })).toBeVisible();
    await expectCleanLayout(page, 'S3 triage');
    // A Red suggestion with its findings and a unit-slip question: the fullest decision bar.
    await page.getByLabel('Age', { exact: true }).fill('40');
    await page.getByRole('radio', { name: 'Male', exact: true }).click();
    await page.getByRole('radio', { name: 'Noisy breathing / stridor' }).click();
    await page.getByLabel('SpO2 (%)', { exact: true }).fill('88');
    await page.getByLabel('Temperature (°F)', { exact: true }).fill('37.4');
    await expect(page.getByText('Did you mean °C?')).toBeVisible();
    await expectCleanLayout(page, 'S3 triage, Red with a unit slip');
  });

  test('S5 board and patient view', async ({ page }) => {
    const api = new FakeApi(sessionFor('Doctor'));
    await api.attach(page);
    const green = boardItem('041', 'green');
    api.board = [boardItem('040', null), green, boardItem('042', 'red')];
    api.details.set(green.arrivalId, {
      arrivalId: green.arrivalId,
      token: green.token,
      patientLabel: green.displayName,
      arrivedAt: green.arrivedAt,
      status: 'waiting',
      currentZone: 'green',
      nextRetriageDueAt: inMin(20),
      version: 1,
      patient: { name: green.displayName, sex: 'female', ageYears: 40, uhid: null },
      firstDoctorAt: null,
      flags: { pregnant: false, drugAllergy: false, mlc: 'none', unknownPatient: false },
      triages: [],
      assessments: [],
      treatments: [],
      mlcEvents: [],
      disposition: null,
      ehealthLink: null,
    });
    await signIn(page);
    await expect(page.getByTestId('board-row')).toHaveCount(3);
    await expectCleanLayout(page, 'S5 board');
    await page.getByRole('link', { name: 'Open 041' }).click();
    await expect(page.getByRole('button', { name: 'Record disposition' })).toBeVisible();
    await expectCleanLayout(page, 'S5 patient view');
  });
});
