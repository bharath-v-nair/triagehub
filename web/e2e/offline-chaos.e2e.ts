import { randomInt } from 'node:crypto';
import { type Browser, type BrowserContext, type Page, expect, test } from '@playwright/test';

/**
 * Offline chaos in a real browser, against a RUNNING stack (playwright.demo.config.ts): the proof behind "offline-first
 * registration and triage with safe sync". Each device is its own browser context; `context.setOffline` cuts it off.
 * Every test makes up its own patient names and counts only those on the server, so the stack can be reused.
 * Synthetic data only.
 */

const N = 5;

async function device(
  browser: Browser,
  kind: 'desk' | 'tablet' | 'laptop',
  role: string,
  viewport: { width: number; height: number },
  touch = false,
  // The service worker answers a lost connection itself (504) and hides requests from page.route; the chaos test needs to see them.
  noServiceWorker = false,
): Promise<{ context: BrowserContext; page: Page }> {
  const context = await browser.newContext({
    viewport,
    hasTouch: touch,
    ...(noServiceWorker ? { serviceWorkers: 'block' as const } : {}),
  });
  const page = await context.newPage();
  await page.goto(`/api/v1/dev#device=${kind}&role=${role}`);
  await page.waitForURL((url) => !url.pathname.startsWith('/api/'), { timeout: 30_000 });
  return { context, page };
}

/** A run tag no other run shares, so the board can be filtered to this test's patients. */
const tag = () => `Chaos${randomInt(100_000, 999_999)}`;
const nameOf = (t: string, i: number) => `${t} Patient${i}`;

/** Registers one synthetic patient and moves on. `beforeNext` checks the "Registered" panel: "Next patient" closes it. */
async function register(desk: Page, name: string, beforeNext?: () => Promise<void>): Promise<void> {
  await desk.getByLabel('Search name, UHID or phone').fill(name);
  await desk.getByRole('button', { name: 'New patient' }).click();
  await desk.getByLabel('Age (years)').fill('47');
  await desk.getByRole('radio', { name: 'Male', exact: true }).click();
  await desk.getByLabel('Phone', { exact: true }).fill(`90000${randomInt(10000, 99999)}`);
  await desk.getByLabel('Address', { exact: true }).fill('Synthetic Lane, Thiruvananthapuram');
  await desk.getByRole('button', { name: /^Register and print/ }).click();
  // The arrival is saved on the device at once; the token comes only from the server.
  await expect(desk.getByText(name).first()).toBeVisible();
  await beforeNext?.();
  await desk.getByRole('button', { name: /^Next patient/ }).click();
}

/** What the server holds for this run's patients (the board, read by a doctor's device). */
async function serverArrivals(doctor: Page, t: string) {
  // Through the page (its own cookies), as the app reads it.
  const { status, json } = await doctor.evaluate(async () => {
    const res = await fetch('/api/v1/board', { credentials: 'include' });
    return { status: res.status, json: await res.json() };
  });
  expect(status, JSON.stringify(json)).toBe(200);
  const body = json as {
    items: {
      arrivalId: string;
      displayName: string;
      zone: string | null;
      triagedByRole: string | null;
    }[];
  };
  return body.items.filter((i) => i.displayName.includes(t));
}

async function expectExactly(
  doctor: Page,
  t: string,
  names: string[],
  check?: (zone: string | null) => void,
) {
  await expect
    .poll(async () => (await serverArrivals(doctor, t)).length, {
      timeout: 60_000,
      message: 'arrivals on the server',
    })
    .toBe(names.length);
  const items = await serverArrivals(doctor, t);
  // 0 lost, 0 duplicated: each name exactly once.
  expect(items.map((i) => i.displayName).sort()).toEqual([...names].sort());
  expect(new Set(items.map((i) => i.arrivalId)).size).toBe(names.length);
  if (check) for (const i of items) check(i.zone);
}

test.describe('offline chaos', () => {
  test(`desk offline: ${N} registrations queue on the device, then arrive once each`, async ({
    browser,
  }) => {
    const t = tag();
    const names = Array.from({ length: N }, (_, i) => nameOf(t, i));
    const desk = await device(browser, 'desk', 'DEO', { width: 1366, height: 768 });
    const doctor = await device(browser, 'laptop', 'Doctor', { width: 1536, height: 864 });

    await desk.context.setOffline(true);
    const panel = desk.page.getByRole('region', { name: 'Registered', exact: true });
    for (const n of names)
      await register(desk.page, n, async () => {
        // The operator is told at once: saved on this device, no token yet.
        await expect(panel).toContainText(n);
        await expect(panel.getByRole('status')).toHaveText(/^\s*Saved on this device\. The token/);
        await expect(panel.getByTestId('issued-token')).toHaveCount(0);
      });
    // And it stays on screen after "Next patient": every one is listed with no token, as not sent.
    const today = desk.page.getByRole('region', { name: 'Registered today' });
    for (const n of names) {
      const row = today.getByRole('row').filter({ hasText: n });
      await expect(row).toContainText('On this device, not sent yet');
      await expect(row.getByRole('cell').first()).toHaveText('—');
    }
    // Nothing reached the server while offline.
    expect(await serverArrivals(doctor.page, t)).toHaveLength(0);

    await desk.context.setOffline(false);
    await expectExactly(doctor.page, t, names);
    await desk.context.close();
    await doctor.context.close();
  });

  test('connection lost mid-sync: the server got the request, the device did not hear back; the retry makes no second arrival', async ({
    browser,
  }) => {
    const t = tag();
    const names = Array.from({ length: 3 }, (_, i) => nameOf(t, i));
    const desk = await device(browser, 'desk', 'DEO', { width: 1366, height: 768 }, false, true);
    const doctor = await device(browser, 'laptop', 'Doctor', { width: 1536, height: 864 });

    // Each POST /arrivals reaches the server, then the answer is cut: the worst case for a duplicate. Only the first try per patient.
    const cut = new Set<string>();
    await desk.page.route('**/api/v1/arrivals', async (route) => {
      const req = route.request();
      if (req.method() !== 'POST') return route.continue();
      const key = req.headers()['idempotency-key'] ?? '';
      if (cut.has(key)) return route.continue();
      await route.fetch();
      cut.add(key);
      await route.abort('connectionreset');
    });

    // The retry of each command is answered 200 ("seen before: the existing arrival"), not 201.
    const replies: number[] = [];
    desk.page.on('response', (r) => {
      if (r.request().method() === 'POST' && r.url().endsWith('/api/v1/arrivals'))
        replies.push(r.status());
    });

    await desk.context.setOffline(true);
    for (const n of names) await register(desk.page, n);
    await desk.context.setOffline(false);

    // The server has them (the first try arrived); the device does not know, so it sends again with the same key.
    await expectExactly(doctor.page, t, names);
    await expect
      .poll(() => replies.filter((s) => s === 200).length, {
        timeout: 90_000,
        message: `replies ${replies}`,
      })
      .toBeGreaterThanOrEqual(names.length);
    // Every first try was really cut after the server got it.
    expect(cut.size).toBe(names.length);
    // The retry has happened and still no second arrival.
    await expectExactly(doctor.page, t, names);
    await desk.context.close();
    await doctor.context.close();
  });

  test(`tablet offline: ${N} triages queue ("Not sent"), then are sent once each`, async ({
    browser,
  }) => {
    const t = tag();
    const names = Array.from({ length: N }, (_, i) => nameOf(t, i));
    const desk = await device(browser, 'desk', 'DEO', { width: 1366, height: 768 });
    const doctor = await device(browser, 'laptop', 'Doctor', { width: 1536, height: 864 });
    for (const n of names) await register(desk.page, n);
    await expectExactly(doctor.page, t, names);

    const tablet = await device(browser, 'tablet', 'Nurse', { width: 1280, height: 800 }, true);
    const page = tablet.page;
    await page.goto('/triage');
    for (const n of names)
      await expect(page.getByTestId('retriage-row').filter({ hasText: n })).toBeVisible({
        timeout: 30_000,
      });

    await tablet.context.setOffline(true);
    for (const n of names) {
      await page.getByTestId('retriage-row').filter({ hasText: n }).click();
      await page.getByRole('radio', { name: 'Patent airway' }).click();
      const vitals: Record<string, string> = {
        'Resp. rate (/min)': '18',
        'SpO2 (%)': '97',
        'Pulse (/min)': '88',
        'Systolic BP (mmHg)': '130',
        'Diastolic BP (mmHg)': '84',
        'Temperature (°F)': '98.8',
      };
      for (const [label, value] of Object.entries(vitals))
        await page.getByLabel(label, { exact: true }).fill(value);
      await page.getByRole('radio', { name: 'Alert', exact: true }).click();
      await page
        .getByRole('radiogroup', { name: 'Suspected cervical spine injury' })
        .getByRole('radio', { name: 'No', exact: true })
        .click();
      await page.getByRole('button', { name: 'Fever', exact: true }).click();
      await page.getByRole('button', { name: /^Confirm/ }).click();
      await page
        .getByRole('dialog', { name: 'Confirm patient before saving' })
        .getByRole('button', { name: /^Yes, save triage/ })
        .click();
      await expect(page.getByTestId('retriage-row').filter({ hasText: n })).toContainText(
        'Not sent',
      );
    }
    // Queued on the tablet; the server knows none of them as triaged.
    expect((await serverArrivals(doctor.page, t)).every((i) => i.zone === null)).toBe(true);

    await tablet.context.setOffline(false);
    await expect
      .poll(
        async () => (await serverArrivals(doctor.page, t)).filter((i) => i.zone !== null).length,
        { timeout: 90_000 },
      )
      .toBe(N);
    for (const n of names)
      await expect(page.getByTestId('retriage-row').filter({ hasText: n })).not.toContainText(
        'Not sent',
        { timeout: 30_000 },
      );
    // Still exactly N arrivals, each triaged by the nurse once.
    await expectExactly(doctor.page, t, names, (zone) => expect(zone).not.toBeNull());
    for (const c of [desk, doctor, tablet]) await c.context.close();
  });
});
