import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, collectConsole } from './fake-api';
import { smallText } from './text-size';

/** Committed with the PR when run with SCREENSHOTS=1 (plan step 1.9). */
const shot = (page: Page, name: string) =>
  process.env['SCREENSHOTS']
    ? page.screenshot({ path: `docs/screenshots/${name}-${test.info().project.name}.png` })
    : Promise.resolve();

/** A paired display: a device credential, no staff session (LLD §4.7). */
function displayApi(): FakeApi {
  const api = new FakeApi({
    staffId: '',
    displayName: '',
    roles: [],
    siteId: randomUUID(),
    deviceKind: 'display',
    idleHideSeconds: 0,
    shiftExpiresAt: new Date(Date.now() + 12 * 3600_000).toISOString(),
  });
  api.signedIn = api.account;
  api.feedVersion = 40;
  api.display = {
    feedVersion: 40,
    queues: [
      { zone: null, tokens: ['053', '055', 'D1-07'] },
      { zone: 'yellow', tokens: ['038', '046', '049'] },
      { zone: 'green', tokens: ['037', '040', '042', '045'] },
    ],
    withDoctor: ['029', '031', '033'],
  };
  return api;
}

/**
 * The app routes from the cached session and checks it in the background (ADR 0004), so a device's first open lands on
 * sign-in; once GET /session has been cached the display opens on /display, as a paired TV does after pairing.
 */
async function goToDisplay(page: Page) {
  const checked = page.waitForResponse('**/api/v1/session');
  await page.goto('/signin');
  await checked;
  await expect(async () => {
    await page.goto('/display');
    await expect(page).toHaveURL(/\/display$/, { timeout: 500 });
  }).toPass();
}

async function open(page: Page, api: FakeApi, hub = new FakeHub()) {
  await api.attach(page);
  await hub.attach(page, api);
  await goToDisplay(page);
  await expect(page.getByRole('region', { name: 'Yellow waiting', exact: true })).toBeVisible();
  return hub;
}

const panel = (page: Page, name: string) => page.getByRole('region', { name, exact: true });

/** Parts of the screen past its edges, and tokens wider than their slot (the host clips, so the page never scrolls). */
function outOfBounds(page: Page): Promise<string[]> {
  return page.locator('th-display-screen').evaluate(async (host) => {
    // Measured with the real fonts: a fallback font is wider.
    await document.fonts.ready;
    const out: string[] = [];
    for (const el of host.querySelectorAll<HTMLElement>(
      ':scope > *, .banner-body p, [data-token]',
    )) {
      const r = el.getBoundingClientRect();
      if (r.width === 0 || r.height === 0) continue;
      if (r.bottom > innerHeight + 0.5 || r.right > innerWidth + 0.5 || r.left < -0.5)
        out.push(
          `off screen: ${el.className || el.tagName} ${el.textContent?.trim().slice(0, 30)}`,
        );
      if (el.hasAttribute('data-token') && el.scrollWidth > el.clientWidth)
        out.push(`token too wide: ${el.textContent}`);
    }
    return out;
  });
}

test.describe('S6 waiting-room display (ADR 0016)', () => {
  test('shows tokens by queue, no Red list, a neutral "Now calling", and reads display endpoints only', async ({
    page,
  }) => {
    const logs = collectConsole(page);
    const api = displayApi();
    await open(page, api);

    await expect(panel(page, 'Waiting to see a nurse').locator('[data-token]')).toHaveText([
      '053',
      '055',
      'D1-07',
    ]);
    await expect(panel(page, 'Yellow waiting').locator('[data-token]')).toHaveText([
      '038',
      '046',
      '049',
    ]);
    await expect(panel(page, 'Green waiting').locator('[data-token]')).toHaveCount(4);
    await expect(panel(page, 'With doctor').locator('[data-token]')).toHaveText([
      '029',
      '031',
      '033',
    ]);
    await expect(page.getByText(/\bRed\b/)).toHaveCount(0);
    // No Call endpoint yet (ADR 0016; API gap): the banner says where calls will appear and never shows a token.
    const banner = panel(page, 'Now calling');
    await expect(banner).toContainText('Your token will be called here.');
    await expect(banner.locator('[data-token]')).toHaveCount(0);
    await expect(page.getByTestId('clock')).toBeVisible();
    // The staff header is not on a public screen.
    await expect(page.getByRole('button', { name: 'Lock / Switch user' })).toHaveCount(0);
    // Readable without scrolling at every size: nothing runs off the screen and no token runs into its neighbour.
    expect(await outOfBounds(page)).toEqual([]);
    // Read at a distance: no text under 14 px, even on a 720p screen.
    expect(await smallText(page.locator('th-display-screen'))).toEqual([]);
    await shot(page, 's6-display');

    // Review S4: display endpoints only, nothing written, no staff feed.
    const paths = api.received.map((r) => `${r.method} ${r.path}`);
    expect(
      paths.filter(
        (p) => !/^(GET \/session|GET \/display(\/changes)?|POST \/hubs\/live\/negotiate)$/.test(p),
      ),
    ).toEqual([]);
    expect(logs.join('\n')).not.toMatch(/Synthetic/);
  });

  test('a token moves within 2 s of a hub push, and a name in a payload is never shown', async ({
    page,
  }) => {
    const api = displayApi();
    const hub = await open(page, api);
    await expect.poll(() => hub.connected).toBe(1);

    const started = Date.now();
    hub.push('displayChanged', {
      version: 41,
      token: '053',
      zone: 'yellow',
      state: 'waiting',
      name: 'Synthetic Name',
    });
    await expect(panel(page, 'Yellow waiting').locator('[data-token]')).toHaveText(
      ['038', '046', '049', '053'],
      {
        timeout: 2_000,
      },
    );
    expect(Date.now() - started).toBeLessThanOrEqual(2_000);
    hub.push('displayChanged', { version: 42, token: '038', zone: null, state: 'with_doctor' });
    hub.push('displayChanged', { version: 43, token: '029', zone: null, state: 'removed' });
    await expect(panel(page, 'With doctor').locator('[data-token]')).toHaveText(
      ['031', '033', '038'],
      {
        timeout: 2_000,
      },
    );
    await expect(page.getByText('Synthetic Name')).toHaveCount(0);
  });

  test('when the server goes away it says "Not live", dims tokens and hides the clock; back live, it catches up', async ({
    page,
  }) => {
    const api = displayApi();
    const hub = await open(page, api);
    await expect.poll(() => hub.connected).toBe(1);
    const tokens = page.locator('[data-token]');

    for (const k of ['POST /hubs/live/negotiate', 'GET /display/changes'])
      api.answers.set(k, () => ({ status: 0 }));
    hub.drop();
    await expect(page.getByRole('status').filter({ hasText: 'Not live' })).toBeVisible({
      timeout: 5_000,
    });
    await expect(panel(page, 'Now calling')).toContainText(
      /Not live since \d\d:\d\d\. Staff will call you in person\./,
    );
    await expect(page.getByTestId('clock')).toHaveCount(0);
    await expect(tokens.first()).toHaveAttribute('data-stale', 'true');
    // The longer not-live message still fits its fixed-height banner.
    expect(await outOfBounds(page)).toEqual([]);
    await shot(page, 's6-display-not-live');

    // Missed while away: 055 went to Green. The display catches up by version when the hub is back.
    api.displayChanges = [{ version: 44, token: '055', zone: 'green', state: 'waiting' } as never];
    api.answers.clear();
    await expect(page.getByTestId('clock')).toBeVisible({ timeout: 20_000 });
    await expect(tokens.first()).not.toHaveAttribute('data-stale');
    // Back on the hub, pushes arrive within 2 s again.
    await expect.poll(() => hub.connected, { timeout: 20_000 }).toBe(1);
    hub.push('displayChanged', { version: 45, token: '053', zone: null, state: 'with_doctor' });
    await expect(panel(page, 'With doctor').locator('[data-token]')).toContainText(['053'], {
      timeout: 2_000,
    });
    await expect(panel(page, 'Green waiting').locator('[data-token]')).toContainText(['055']);
    expect(api.sent('GET', '/display/changes').length).toBeGreaterThan(0);
  });

  test('pages a long queue every 15 s and says which page is shown', async ({ page }) => {
    const api = displayApi();
    api.display = {
      feedVersion: 40,
      queues: [
        { zone: null, tokens: ['053', '055', '058', '061', 'D1-07', 'D1-08'] },
        { zone: 'yellow', tokens: ['038', '046', '049', '052', '056', '059', '062', '064'] },
        { zone: 'green', tokens: ['037', '040', '042', '045', '048', '051', '054', '057'] },
      ],
      withDoctor: ['029', '031', '033', '035', '036', '039', '043', '044'],
    };
    await open(page, api);
    await expect(panel(page, 'Yellow waiting').locator('[data-token]')).toHaveCount(6);
    await expect(panel(page, 'Yellow waiting').getByLabel(/^Page 1 of 2/)).toBeVisible();
    await expect(panel(page, 'Waiting to see a nurse').getByLabel(/^Page/)).toHaveCount(0);
    await shot(page, 's6-display-busy');
  });

  test('the widest tokens of a busy day and of offline registration fit their slots', async ({
    page,
  }) => {
    const api = displayApi();
    api.display = {
      feedVersion: 40,
      queues: [
        { zone: null, tokens: ['1043', 'D1-107', '1048', 'D2-118', '1051', '1055'] },
        { zone: 'yellow', tokens: ['1038', '1046', 'D1-109'] },
        { zone: 'green', tokens: ['1037', 'D3-140'] },
      ],
      withDoctor: ['1029', 'D1-101', '1031', '1033', '1035'],
    };
    await open(page, api);
    await expect(panel(page, 'With doctor').locator('[data-token]')).toHaveCount(5);
    expect(await outOfBounds(page)).toEqual([]);
  });

  test('a failed first load says the display is unavailable, not that nobody is waiting', async ({
    page,
  }) => {
    const api = displayApi();
    api.answers.set('GET /display', () => ({ status: 503, body: { status: 503 } }));
    await api.attach(page);
    await goToDisplay(page);
    await expect(page.getByText('Token display unavailable')).toBeVisible();
    await expect(page.getByText('None')).toHaveCount(0);
  });

  test('an unpaired or revoked display says so', async ({ page }) => {
    const api = displayApi();
    api.answers.set('GET /display', () => ({ status: 403, body: { status: 403 } }));
    await api.attach(page);
    await goToDisplay(page);
    await expect(page.getByText("This display isn't paired to a site")).toBeVisible();
    // A patient reading it still knows what happens next.
    await expect(
      page.getByText('Staff will call you in person. Please ask at the desk.'),
    ).toBeVisible();
  });
});
