import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, outbox, sessionFor, signIn } from './fake-api';

/**
 * S3 on the tablet, gloved, for nurses and doctors (ADR 0022, DESIGN.md): portrait is one pane at a time, small whole
 * numbers are stepped and the pain score is one tap, every target is at least 48 px, no text is under 14 px, and the
 * confirm step names who is triaging and which rules suggested the zone.
 */
function item(token: string) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 52,
    sex: 'male',
    mainComplaint: null,
    zone: null,
    arrivedAt: new Date(Date.now() - 5 * 60_000).toISOString(),
    waitingMinutes: 5,
    timerState: 'on_time',
    stage: 'registered',
    status: 'waiting',
    nextRetriageDueAt: null,
    version: 1,
  };
}

async function onTablet(page: Page, role: 'Nurse' | 'Doctor', name: string, token: string) {
  const api = new FakeApi({ ...sessionFor(role, name), deviceKind: 'tablet' });
  api.board = [item(token), item(String(Number(token) + 1))];
  await api.attach(page);
  await signIn(page);
  await expect(page).toHaveURL(role === 'Doctor' ? /\/board$/ : /\/triage$/);
  if (role === 'Doctor') await page.getByRole('link', { name: 'Triage' }).click();
  await page.getByTestId('retriage-row').filter({ hasText: token }).click();
  return api;
}

const list = (page: Page) => page.getByRole('navigation', { name: /^Waiting/ });
const form = (page: Page) => page.getByRole('form', { name: /triage · token/i });

async function readings(page: Page) {
  await page.getByRole('radio', { name: 'Patent airway' }).click();
  for (const [label, value] of Object.entries({
    'Resp. rate (/min)': '18',
    'SpO2 (%)': '98',
    'Pulse (/min)': '84',
    'Systolic BP (mmHg)': '124',
    'Diastolic BP (mmHg)': '78',
  }))
    await page.getByLabel(label, { exact: true }).fill(value);
  await page.getByRole('radio', { name: 'Voice', exact: true }).click();
  await page
    .getByRole('radiogroup', { name: 'Suspected cervical spine injury' })
    .getByRole('radio', { name: 'No', exact: true })
    .click();
}

test.describe('S3 triage on a tablet', () => {
  test('portrait: the open patient fills the screen and the list is one tap back', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    await onTablet(page, 'Nurse', 'Asha R', '301');
    await expect(form(page)).toBeVisible();
    await expect(list(page)).toBeHidden();
    // The decision bar is on screen with the form, not below it.
    await expect(page.getByTestId('decision')).toBeInViewport();

    // Focus follows the pane: the form's heading on open, the patient's row again on the way back.
    await expect(page.locator('#tf-title')).toBeFocused();
    await page.getByRole('button', { name: /^Back to list/ }).click();
    await expect(list(page)).toBeVisible();
    await expect(form(page)).toBeHidden();
    await expect(page.getByTestId('retriage-row').filter({ hasText: '301' })).toBeFocused();
    await page.getByTestId('retriage-row').filter({ hasText: '302' }).click();
    await expect(form(page)).toContainText('302');

    // A glove brush on "Back to list" never drops readings silently: it asks first.
    await page.getByLabel('SpO2 (%)', { exact: true }).fill('91');
    await page.getByRole('button', { name: /^Back to list/ }).click();
    await expect(page.getByRole('alert').filter({ hasText: 'not saved' })).toBeVisible();
    await page.getByRole('button', { name: 'Stay' }).click();
    await expect(page.getByLabel('SpO2 (%)', { exact: true })).toHaveValue('91');
    await page.getByRole('button', { name: /^Back to list/ }).click();
    await page.getByRole('button', { name: 'Leave without saving' }).click();
    await expect(list(page)).toBeVisible();
    await page.getByTestId('retriage-row').filter({ hasText: '302' }).click();

    // Landscape has room for both, so there is nothing to go back to.
    await page.setViewportSize({ width: 1280, height: 800 });
    await expect(list(page)).toBeVisible();
    await expect(form(page)).toBeVisible();
    await expect(page.getByRole('button', { name: /^Back to list/ })).toBeHidden();
  });

  test('the A to E sections are one tap away, in the order of the patient page', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    await onTablet(page, 'Nurse', 'Asha R', '311');
    const nav = page.getByRole('navigation', { name: 'Form sections' });
    await expect(nav.getByRole('button')).toHaveText([
      /A\s*Airway/,
      /B\s*Breathing/,
      /C\s*Circulation/,
      /D\s*Disability/,
      /E\s*Exposure/,
      'Injury',
      'Complaints',
      'Other',
    ]);
    await nav.getByRole('button', { name: /Exposure/ }).click();
    await expect(page.getByRole('heading', { name: 'Exposure' })).toBeInViewport();
  });

  test('a doctor steps the GCS, taps the pain score, and the confirm step names the doctor and the rules', async ({
    page,
  }) => {
    await page.setViewportSize({ width: 800, height: 1280 });
    const api = await onTablet(page, 'Doctor', 'Anil K', '321');
    await readings(page);

    // GCS is one tap on its 3–15 scale: no tap lands on a normal 15 by default.
    const gcs = page.getByRole('radiogroup', { name: 'GCS (3–15)' });
    await expect(gcs.getByRole('radio', { checked: true })).toHaveCount(0);
    await gcs.getByRole('radio', { name: '11', exact: true }).click();
    await expect(gcs.getByRole('radio', { name: '11', exact: true })).toHaveAttribute(
      'aria-checked',
      'true',
    );
    await expect(page.getByTestId('suggestion')).toContainText('Red');
    await expect(page.getByTestId('decision')).toContainText('GCS 11 ·');

    await page
      .getByRole('radiogroup', { name: 'Pain (0–10)' })
      .getByRole('radio', { name: '6' })
      .click();
    // On/off answers are toggles the size of every other choice, never browser check boxes.
    await expect(page.locator('input[type="checkbox"]')).toHaveCount(0);
    await page.getByRole('checkbox', { name: 'Known diabetic' }).click();
    await expect(page.getByRole('checkbox', { name: 'Known diabetic' })).toHaveAttribute(
      'aria-checked',
      'true',
    );
    await page.getByLabel('Temperature (°F)', { exact: true }).fill('98.4');

    await page.getByRole('button', { name: /^Confirm/ }).click();
    const dialog = page.getByRole('dialog', { name: 'Confirm patient before saving' });
    await expect(dialog).toContainText('Triaged by Dr Anil K');
    await expect(dialog).toContainText(`matches rules v${api.ruleVersion['versionNo']}`);
    await dialog.getByRole('button', { name: /^Yes, save triage/ }).click();
    await expect
      .poll(async () =>
        (await outbox(page)).filter((e) => e.kind === 'RecordTriage').map((e) => e.status),
      )
      .toEqual(['synced']);
    const sent = api.received.find((r) => r.method === 'POST' && r.path.endsWith('/triages'));
    expect(sent?.body).toMatchObject({
      suggestedZone: 'red',
      confirmedZone: 'red',
      inputs: { gcs: 11, painScore: 6, knownDiabetic: true },
    });
  });

  for (const [w, h] of [
    [800, 1280],
    [1280, 800],
  ] as const) {
    test(`gloves at ${w}×${h}: every target is at least 48 px and no text is under 14 px`, async ({
      page,
    }) => {
      await page.setViewportSize({ width: w, height: h });
      await onTablet(page, 'Nurse', 'Asha R', '331');
      await readings(page);
      // Nothing Red or Yellow and no Green item yet: the bar says why it can't suggest, and offers the next step.
      await expect(page.getByTestId('suggestion')).toContainText('Incomplete');
      await expect(page.getByTestId('decision')).toContainText(
        'No Red or Yellow rule fired. Green needs a Green list item.',
      );
      await page.getByRole('button', { name: 'Tick a complaint' }).click();
      await page.getByRole('button', { name: 'Drug Overdose', exact: true }).click();
      await expect(page.getByTestId('suggestion')).toContainText('Yellow');
      await page.getByRole('button', { name: 'Choose another zone' }).click();
      await page
        .getByRole('radiogroup', { name: 'Choose the zone' })
        .getByRole('radio', { name: 'Green' })
        .click();
      await page.getByRole('radio', { name: 'Clinical judgement' }).click();
      // However full the bar gets (lowering shows six reasons and a note), its save button stays on screen.
      await expect(page.getByRole('button', { name: 'Save Green with reason' })).toBeInViewport();
      const report = await page.evaluate(() => {
        const visible = (el: Element) => {
          const r = el.getBoundingClientRect();
          const s = getComputedStyle(el);
          return (
            r.width > 0 && r.height > 0 && s.visibility !== 'hidden' && !el.closest('.sr-only')
          );
        };
        const root = document.querySelector('th-triage-screen')!;
        const small = [...root.querySelectorAll('button, input, [role="radio"], [role="checkbox"]')]
          .filter(visible)
          .map((el) => ({ el, r: el.getBoundingClientRect() }))
          // A typed value is reached through its whole tile, which is the target (checked below).
          .filter(
            ({ el, r }) => !el.matches('input.v-input') && (r.height < 47.5 || r.width < 47.5),
          )
          .map(
            ({ el, r }) =>
              `${el.textContent?.trim() || el.getAttribute('aria-label')} ${Math.round(r.width)}×${Math.round(r.height)}`,
          );
        const tiles = [...root.querySelectorAll('.vital')]
          .filter(visible)
          .filter((el) => el.getBoundingClientRect().height < 47.5)
          .map((el) => `tile ${el.textContent?.trim()}`);
        const tiny = [...root.querySelectorAll('*')]
          .filter((el) => [...el.childNodes].some((n) => n.nodeType === 3 && n.textContent!.trim()))
          .filter(visible)
          .filter((el) => parseFloat(getComputedStyle(el).fontSize) < 14)
          .map((el) => `${el.textContent?.trim().slice(0, 30)} ${getComputedStyle(el).fontSize}`);
        return { small: [...small, ...tiles], tiny };
      });
      expect(report.small).toEqual([]);
      expect(report.tiny).toEqual([]);
    });
  }
});
