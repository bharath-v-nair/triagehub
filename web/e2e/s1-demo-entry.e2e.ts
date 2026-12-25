import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor } from './fake-api';

/**
 * The hosted demo's entry (ADR 0052): its image writes a mark into index.html, so here the served page gets the same mark.
 * One tap on a role opens its screen; no PIN, no password and no "Locked" on the way, whatever an earlier visit left.
 */
async function hostedDemo(page: Page): Promise<FakeApi> {
  await page.route(
    (url) => !url.pathname.startsWith('/api/'),
    async (route) => {
      if (route.request().resourceType() !== 'document') return route.fallback();
      const response = await route.fetch();
      const body = (await response.text()).replace(
        '<title>',
        '<meta name="triagehub-demo" content="on" /><title>',
      );
      await route.fulfill({ response, body });
    },
  );
  const api = new FakeApi(sessionFor('Nurse'));
  let kind: string | null = null;
  api.answers.set('GET /try/info', () => ({ status: 200, body: { pin: '4821' } }));
  api.answers.set('GET /session', () =>
    api.signedIn
      ? { status: 200, body: api.signedIn }
      : {
          status: 401,
          body: { code: kind ? 'session_required' : 'device_required', deviceKind: kind },
        },
  );
  api.answers.set('POST /try/device', (req) => {
    kind = (req.postDataJSON() as { kind: string }).kind;
    const tv = kind === 'wall_board' || kind === 'display';
    api.signedIn = tv ? ({ roles: [], deviceKind: kind, idleHideSeconds: 0 } as never) : null;
    if (kind === 'wall_board') api.wallBoard = [];
    return { status: 201, body: { kind } };
  });
  api.answers.set('POST /try/session', (req) => {
    const { role } = req.postDataJSON() as { role: string };
    // The idle time of a real tablet: the demo must not lock even if the server forgets to say 0.
    api.signedIn = { ...sessionFor(role), deviceKind: kind!, idleHideSeconds: 120 };
    return { status: 201, body: api.signedIn };
  });
  await api.attach(page);
  return api;
}

const role = (page: Page, name: string) =>
  page.getByRole('main').getByRole('button', { name: new RegExp(`^${name}`) });
const bar = (page: Page) => page.getByRole('navigation', { name: 'Demo' });
const start = (page: Page) =>
  page.getByRole('heading', { level: 1, name: 'Who needs a doctor first?' });

async function noLockAnywhere(page: Page): Promise<void> {
  await expect(page.getByText(/Locked/)).toHaveCount(0);
  await expect(page.getByText(/PIN/)).toHaveCount(0);
  await expect(page.getByLabel('Password')).toHaveCount(0);
  await expect(page.getByRole('button', { name: /Lock/ })).toHaveCount(0);
}

const hide = (page: Page, state: 'hidden' | 'visible') =>
  page.evaluate((s) => {
    Object.defineProperty(document, 'visibilityState', { value: s, configurable: true });
    document.dispatchEvent(new Event('visibilitychange'));
  }, state);

/** What the old demo left in the browser: a lock, and the names of people whose shift was on another device. */
const leaveOldLock = (page: Page) =>
  page.evaluate(
    (nurse) =>
      new Promise<void>((done, fail) => {
        const open = indexedDB.open('triagehub-live');
        open.onerror = () => fail(open.error);
        open.onsuccess = () => {
          const tx = open.result.transaction('meta', 'readwrite');
          tx.objectStore('meta').put({ key: 'locked', value: true });
          tx.objectStore('meta').put({ key: 'session', value: nurse });
          tx.objectStore('meta').put({
            key: 'roster',
            value: [{ session: nurse, signedInAt: Date.now() }],
          });
          tx.oncomplete = () => {
            open.result.close();
            done();
          };
        };
      }),
    sessionFor('Nurse', 'Nurse S01'),
  );

const kept = (page: Page) =>
  page.evaluate(
    () =>
      new Promise<string[]>((done) => {
        const open = indexedDB.open('triagehub-live');
        open.onsuccess = () => {
          const all = open.result.transaction('meta').objectStore('meta').getAll();
          all.onsuccess = () => {
            open.result.close();
            done(all.result.map((r) => JSON.stringify(r)));
          };
        };
      }),
  );

const sideways = (page: Page) =>
  page.evaluate(() => document.documentElement.scrollWidth - document.documentElement.clientWidth);

test.describe('the hosted demo', () => {
  test('first visit: the start screen, and one tap opens the nurse’s screen', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await expect(start(page)).toBeVisible();
    await expect(page.getByText('All patients are made up.')).toBeVisible();
    await expect(page.getByText('Do not type real details.')).toBeVisible();
    await noLockAnywhere(page);
    await role(page, 'Nurse').click();
    await expect(page).toHaveURL(/\/triage$/);
    await expect(bar(page).getByRole('button', { name: 'Nurse' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await noLockAnywhere(page);
  });

  test('the main action opens the live board', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await page.getByRole('button', { name: 'Open the doctor’s board' }).click();
    await expect(page).toHaveURL(/\/board$/);
  });

  test('a return visit with an old lock starts at the start screen, and a tap clears lock and names', async ({
    page,
  }) => {
    await hostedDemo(page);
    await page.goto('/');
    await expect(start(page)).toBeVisible();
    await leaveOldLock(page);
    await page.goto('/');
    await expect(start(page)).toBeVisible();
    await noLockAnywhere(page);
    await role(page, 'Doctor').click();
    await expect(page).toHaveURL(/\/board$/);
    await noLockAnywhere(page);
    expect((await kept(page)).join()).not.toMatch(/"locked","value":true|Nurse S01/);
  });

  test('nurse to doctor to nurse, one tap each on the bar', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await role(page, 'Nurse').click();
    await expect(page).toHaveURL(/\/triage$/);
    await bar(page).getByRole('button', { name: 'Doctor' }).click();
    await expect(page).toHaveURL(/\/board$/);
    await expect(bar(page).getByRole('button', { name: 'Doctor' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await bar(page).getByRole('button', { name: 'Nurse' }).click();
    await expect(page).toHaveURL(/\/triage$/);
    await noLockAnywhere(page);
    await bar(page).getByRole('button', { name: 'Demo start' }).click();
    await expect(start(page)).toBeVisible();
  });

  test('a TV has the bar too, and one tap leads back to a role', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await role(page, 'Staff TV').click();
    await expect(page).toHaveURL(/\/wall$/);
    await expect(bar(page).getByRole('button', { name: 'Staff TV' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await bar(page).getByRole('button', { name: 'Desk' }).click();
    await expect(page).toHaveURL(/\/registration$/);
  });

  test('a hidden tab does not lock', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await role(page, 'Doctor').click();
    await expect(bar(page)).toBeVisible();
    await hide(page, 'hidden');
    await hide(page, 'visible');
    await expect(page).toHaveURL(/\/board$/);
    await noLockAnywhere(page);
    await page.reload();
    await expect(page).toHaveURL(/\/board$/);
    await noLockAnywhere(page);
  });

  test('an ended session leads back to the start screen, never to a sign-in form', async ({
    page,
  }) => {
    const api = await hostedDemo(page);
    await page.goto('/');
    await role(page, 'Doctor').click();
    await expect(page).toHaveURL(/\/board$/);
    await expect(bar(page)).toBeVisible();
    // Every call is now refused, as after 15 idle minutes on the server.
    const over = () => ({ status: 401, body: { code: 'session_idle', deviceKind: 'laptop' } });
    const answers = new Map(api.answers);
    for (const path of [
      'GET /session',
      'GET /changes',
      'GET /board',
      'GET /staff/doctors-on-shift',
    ])
      api.answers.set(path, over);
    await bar(page).evaluate(() => window.dispatchEvent(new Event('focus')));
    await page.goto('/board');
    await expect(start(page)).toBeVisible();
    await noLockAnywhere(page);
    api.answers.clear();
    answers.forEach((v, k) => api.answers.set(k, v));
    await role(page, 'Doctor').click();
    await expect(page).toHaveURL(/\/board$/);
    // Now with the board open: the next poll finds the session over.
    await expect(bar(page)).toBeVisible();
    for (const path of ['GET /session', 'GET /changes', 'GET /board']) api.answers.set(path, over);
    await expect(start(page)).toBeVisible({ timeout: 25_000 });
    await expect(page.getByText('Your visit timed out. Pick a role.')).toBeVisible();
  });

  for (const path of ['/signin?manual=1', '/wall', '/display', '/triage'])
    test(`nobody signed in on ${path}: the start screen`, async ({ page }) => {
      await hostedDemo(page);
      await page.goto(path);
      await expect(start(page)).toBeVisible();
      await noLockAnywhere(page);
    });

  test('while the server wakes the page says so, and a tap waits for it', async ({ page }) => {
    const api = await hostedDemo(page);
    const awake = new Map(api.answers);
    for (const path of ['GET /session', 'GET /try/info'])
      api.answers.set(path, () => ({ status: 503 }));
    await page.goto('/');
    await expect(start(page)).toBeVisible();
    await role(page, 'Doctor').click();
    await expect(page.getByText('Waking the server, up to a minute…')).toBeVisible();
    awake.forEach((v, k) => api.answers.set(k, v));
    await expect(page).toHaveURL(/\/board$/, { timeout: 15_000 });
  });

  for (const [width, height] of [
    [1180, 820],
    [820, 1180],
    [1440, 900],
    [390, 844],
  ] as const) {
    test(`at ${width}x${height} the bar covers nothing and nothing scrolls sideways`, async ({
      page,
    }) => {
      await page.setViewportSize({ width, height });
      await hostedDemo(page);
      await page.goto('/start');
      await expect(start(page)).toBeVisible();
      expect((await new AxeBuilder({ page }).analyze()).violations).toEqual([]);
      for (const name of ['Nurse', 'Doctor', 'Staff TV', 'Waiting room']) {
        await page.goto('/start');
        await expect(start(page)).toBeVisible();
        expect(await sideways(page)).toBe(0);
        await role(page, name).click();
        await expect(page).not.toHaveURL(/\/start$/);
        await expect(bar(page)).toBeVisible();
        if (name === 'Doctor')
          await expect(page.getByRole('heading', { level: 1, name: 'Zone board' })).toBeVisible();
        expect(await sideways(page)).toBe(0);
        const under = await page.evaluate(
          () => !!document.elementFromPoint(20, 58)?.closest('th-demo-bar'),
        );
        if (name === 'Doctor')
          expect(
            (await new AxeBuilder({ page }).exclude('[data-testid="person"]').analyze()).violations,
          ).toEqual([]);
        expect(under, `${name}: the bar is 56 px and no more`).toBe(false);
      }
    });
  }

  test('on a phone the roles open as a list under the bar', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 });
    await hostedDemo(page);
    await page.goto('/');
    await role(page, 'Nurse').click();
    await expect(page).toHaveURL(/\/triage$/);
    await expect(bar(page).getByRole('button', { name: 'Doctor' })).toBeHidden();
    await bar(page).getByRole('button', { name: 'Nurse', expanded: false }).click();
    await bar(page).getByRole('button', { name: 'Doctor' }).click();
    await expect(page).toHaveURL(/\/board$/);
  });

  test('a slow server does not send a tap back to the start screen', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/');
    await expect(start(page)).toBeVisible();
    await page.route('**/api/v1/session', async (route) => {
      await new Promise((done) => setTimeout(done, 4_000));
      await route.fallback();
    });
    await role(page, 'Doctor').click();
    await expect(page).toHaveURL(/\/board$/, { timeout: 15_000 });
    await expect(bar(page).getByRole('button', { name: 'Doctor' })).toHaveAttribute(
      'aria-current',
      'true',
    );
    await page.waitForTimeout(5_000);
    await expect(page).toHaveURL(/\/board$/);
  });

  test('Back leads to a start screen whose roles still work', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/start');
    await role(page, 'Nurse').click();
    await expect(page).toHaveURL(/\/triage$/);
    await page.goBack();
    await expect(start(page)).toBeVisible();
    await role(page, 'Doctor').click();
    await expect(page).toHaveURL(/\/board$/);
  });

  test('a screen that wants to keep the visitor does not stop a tap', async ({ page }) => {
    await hostedDemo(page);
    await page.goto('/start');
    await role(page, 'Nurse').click();
    await expect(bar(page)).toBeVisible();
    const asked: string[] = [];
    page.on('dialog', (d) => {
      asked.push(d.type());
      void d.dismiss();
    });
    // As the handover screen does once a handover is started.
    await page.evaluate(() => addEventListener('beforeunload', (e) => e.preventDefault()));
    await bar(page).getByRole('button', { name: 'Doctor' }).click();
    await expect(page).toHaveURL(/\/board$/);
    expect(asked).toEqual([]);
  });
});

test('anywhere else there is no start screen and no demo bar', async ({ page }) => {
  await new FakeApi(sessionFor('Nurse')).attach(page);
  await page.goto('/start');
  await expect(page).toHaveURL(/\/signin$/);
  await expect(page.getByLabel('Username')).toBeVisible();
  await expect(bar(page)).toHaveCount(0);
});
