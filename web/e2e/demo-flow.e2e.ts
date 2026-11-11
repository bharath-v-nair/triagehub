import { randomInt } from 'node:crypto';
import { type Browser, type BrowserContext, type Page, expect, test } from '@playwright/test';

/**
 * The Thursday demo, end to end, on a running stack (playwright.demo.config.ts; README "Demo on one laptop").
 * Each device is its own browser context, as each demo window is its own Chrome profile (deploy/demo/open-ed.sh):
 * desk registers → nurse triages on the tablet → doctor re-triages → board → patient page → disposition → wall board
 * → seven-site overview. Signs in through the same dev page addresses the launcher opens. Synthetic data only.
 */

type DeviceKind = 'desk' | 'tablet' | 'laptop' | 'wall_board';
interface Device {
  name: string;
  context: BrowserContext;
  page: Page;
}


async function device(
  browser: Browser,
  name: string,
  kind: DeviceKind,
  role: string | null,
  viewport: { width: number; height: number },
  touch = false,
): Promise<Device> {
  // The hosted demo's shared gate (deploy/hosted/README.md), when it is on.
  const gate = process.env['DEMO_GATE_PASSWORD'];
  const context = await browser.newContext({
    viewport,
    hasTouch: touch,
    ...(gate ? { httpCredentials: { username: 'demo', password: gate } } : {}),
  });
  const page = await context.newPage();
  await page.goto(`/api/v1/dev#device=${kind}${role ? `&role=${role}` : ''}`);
  // The dev page sets the device up and signs in, then opens the app (or the wall board).
  await page.waitForURL((url) => !url.pathname.startsWith('/api/'), { timeout: 30_000 });
  return { name, context, page };
}

const rail = (page: Page) => page.getByRole('navigation', { name: 'Screens' });
const boardRow = (page: Page, token: string) =>
  page
    .getByRole('table', { name: 'Open arrivals' })
    .getByRole('row')
    .filter({ has: page.getByRole('link', { name: `Open ${token}` }) });
const boardLink = (page: Page, token: string) =>
  page.getByRole('table', { name: 'Open arrivals' }).getByRole('link', { name: `Open ${token}` });

async function noNeckInjury(page: Page): Promise<void> {
  await page
    .getByRole('radiogroup', { name: 'Suspected cervical spine injury' })
    .getByRole('radio', { name: 'No', exact: true })
    .click();
}

async function vitals(page: Page, values: Record<string, string>): Promise<void> {
  for (const [label, value] of Object.entries(values)) {
    await page.getByLabel(label, { exact: true }).fill(value);
  }
}

/** The four devices tiled 2×2 into one page that is recorded, when DEMO_VIDEO is set: a backup of the live demo. */
class Stage {
  private running = true;
  private loop?: Promise<void>;
  private tiles: Device[] = [];
  private constructor(
    readonly context: BrowserContext,
    readonly page: Page,
  ) {}

  static async open(browser: Browser, dir: string): Promise<Stage> {
    const context = await browser.newContext({
      viewport: { width: 1470, height: 920 },
      recordVideo: { dir, size: { width: 1470, height: 920 } },
    });
    const page = await context.newPage();
    await page.setContent(`<!doctype html><html><body style="margin:0;background:#111;font:600 20px system-ui;color:#eee">
      <div id="caption" style="height:44px;display:flex;align-items:center;padding:0 16px;background:#0b5d4b">TriageHub: one emergency department, four devices (synthetic data)</div>
      <div style="display:grid;grid-template-columns:1fr 1fr;grid-template-rows:1fr 1fr;gap:4px;height:872px">
        ${[0, 1, 2, 3].map((n) => `<figure style="margin:0;position:relative;overflow:hidden;background:#222"><img id="t-${n}" style="width:100%;height:100%;object-fit:contain"><figcaption id="l-${n}" style="position:absolute;left:8px;bottom:6px;padding:2px 8px;border-radius:4px;background:rgba(0,0,0,.65);font-size:15px">${['Desk', 'Nurse', 'Doctor', 'Wall'][n]}</figcaption></figure>`).join('')}
      </div></body></html>`);
    return new Stage(context, page);
  }

  start(devices: Device[]): void {
    this.tiles = devices;
    this.loop = (async () => {
      while (this.running) {
        for (const [i, d] of this.tiles.entries()) {
          if (!this.running) break;
          const shot = await d.page.screenshot({ type: 'jpeg', quality: 60 }).catch(() => null);
          if (!shot) continue;
          await this.page
            .evaluate(
              ([id, src]) => ((document.getElementById(id) as HTMLImageElement).src = src),
              [`t-${i}`, `data:image/jpeg;base64,${shot.toString('base64')}`] as const,
            )
            .catch(() => undefined);
        }
      }
    })();
  }

  /** Puts another device in a tile (the overview, at the end, where the doctor was). */
  async show(tile: number, d: Device): Promise<void> {
    this.tiles[tile] = d;
    await this.page.evaluate(([i, label]) => (document.getElementById(`l-${i}`)!.textContent = label), [tile, d.name] as const);
  }

  async caption(text: string): Promise<void> {
    await this.page.evaluate((t) => (document.getElementById('caption')!.textContent = t), text);
  }

  async stop(): Promise<string | undefined> {
    this.running = false;
    await this.loop;
    const video = this.page.video();
    await this.context.close();
    return video?.path();
  }
}

test('the demo: desk → nurse → doctor → board → patient → disposition → wall → overview', async ({
  browser,
}, info) => {
  const videoFile = process.env['DEMO_VIDEO'];
  // In the video, each state stays on screen long enough to read.
  const dwell = (ms: number) => (videoFile ? desk.page.waitForTimeout(ms) : Promise.resolve());
  const shot = async (d: Device, step: string) => {
    await d.page.screenshot({ path: info.outputPath(`${step}-${d.name.toLowerCase()}.png`) });
    await dwell(3500);
  };

  const desk = await device(browser, 'Desk', 'desk', 'DEO', { width: 1366, height: 768 });
  const nurse = await device(browser, 'Nurse', 'tablet', 'Nurse', { width: 1280, height: 800 }, true);
  const doctor = await device(browser, 'Doctor', 'laptop', 'Doctor', { width: 1536, height: 864 });
  const wall = await device(browser, 'Wall', 'wall_board', null, { width: 1920, height: 1080 });

  const stage = videoFile ? await Stage.open(browser, info.outputPath('video')) : undefined;
  stage?.start([desk, nurse, doctor, wall]);
  const say = async (text: string) => {
    await stage?.caption(text);
    await dwell(3000);
  };

  // A name nobody else has, so the run can be repeated on the same stack.
  const name = `Synthetic Demo ${randomInt(100_000, 999_999)}`;

  await test.step('1. Desk registers the patient and gets a token', async () => {
    await say('1. Registration desk: the DEO registers the patient and prints the token slip');
    await expect(desk.page).toHaveURL(/\/registration$/);
    await desk.page.getByLabel('Search name, UHID or phone').fill(name);
    await desk.page.getByRole('button', { name: 'New patient' }).click();
    await desk.page.getByLabel('Age (years)').fill('58');
    await desk.page.getByRole('radio', { name: 'Male', exact: true }).click();
    await desk.page.getByLabel('Phone', { exact: true }).fill(`90000${randomInt(10000, 99999)}`);
    await desk.page.getByLabel('Address', { exact: true }).fill('Synthetic Lane, Thiruvananthapuram');
    await desk.page.getByRole('button', { name: /^Register and print/ }).click();
    await expect(desk.page.getByTestId('issued-token')).toHaveText(/^\d{3}$/);
    await shot(desk, '1-registered');
  });
  const token = (await desk.page.getByTestId('issued-token').textContent())!.trim();

  await test.step('2. Nurse triages on the tablet', async () => {
    await say(`2. Nurse on the tablet: opens token ${token}, records the vitals, the rules suggest the zone`);
    await nurse.page.goto('/triage');
    // The waiting list on the tablet: the desk's arrival reaches it by itself.
    const row = nurse.page.getByTestId('retriage-row').filter({ hasText: token });
    await expect(row).toContainText(name, { timeout: 15_000 });
    await row.click();
    await expect(nurse.page.getByRole('heading', { level: 2, name: /^Triage · token/ })).toContainText(name);
    await nurse.page.getByRole('radio', { name: 'Patent airway' }).click();
    await vitals(nurse.page, {
      'Resp. rate (/min)': '18',
      'SpO2 (%)': '97',
      'Pulse (/min)': '88',
      'Systolic BP (mmHg)': '130',
      'Diastolic BP (mmHg)': '84',
      'Temperature (°F)': '98.8',
    });
    await nurse.page.getByRole('radio', { name: 'Alert', exact: true }).click();
    await noNeckInjury(nurse.page);
    await nurse.page.getByRole('button', { name: 'Fever', exact: true }).click();
    await expect(nurse.page.getByTestId('suggestion')).toContainText('Green');
    await shot(nurse, '2a-vitals');
    await nurse.page.getByRole('button', { name: /^Confirm/ }).click();
    const confirm = nurse.page.getByRole('dialog', { name: 'Confirm patient before saving' });
    await expect(confirm).toContainText(name);
    await expect(confirm).toContainText('Triaged by Nurse');
    await shot(nurse, '2b-confirm');
    await confirm.getByRole('button', { name: /^Yes, save triage/ }).click();
    await expect(
      nurse.page.getByRole('status').filter({ hasText: `Triage saved for token ${token}` }),
    ).toBeVisible();
    // Sent from the tablet's queue to the server: only then do the other devices see it.
    await expect(row).toContainText('Green');
    await expect(row).not.toContainText('Not sent', { timeout: 20_000 });
    await shot(nurse, '2c-saved');
  });

  await test.step('3. Doctor re-triages: the patient is now short of breath', async () => {
    await say('3. Doctor on the laptop: re-triages the same patient; SpO₂ has fallen, the rules say Red');
    await doctor.page.goto('/triage');
    const row = doctor.page.getByTestId('retriage-row').filter({ hasText: token });
    await expect(row).toContainText(name, { timeout: 15_000 });
    await row.click();
    await doctor.page.getByRole('radio', { name: 'Patent airway' }).click();
    await vitals(doctor.page, {
      'Resp. rate (/min)': '28',
      'SpO2 (%)': '89',
      'Pulse (/min)': '112',
      'Systolic BP (mmHg)': '128',
      'Diastolic BP (mmHg)': '82',
      'Temperature (°F)': '99.0',
    });
    await doctor.page.getByRole('radio', { name: 'Alert', exact: true }).click();
    await noNeckInjury(doctor.page);
    await expect(doctor.page.getByTestId('suggestion')).toContainText('Red');
    await shot(doctor, '3a-retriage');
    await doctor.page.getByRole('button', { name: /^Confirm/ }).click();
    const confirm = doctor.page.getByRole('dialog', { name: 'Confirm patient before saving' });
    await expect(confirm).toContainText(/Triaged by (Dr|Doctor) /);
    await confirm.getByRole('button', { name: /^Yes, save triage/ }).click();
    await expect(
      doctor.page.getByRole('status').filter({ hasText: `Triage saved for token ${token}` }),
    ).toBeVisible();
    await expect(row).toContainText('Red');
    await expect(row).not.toContainText('Not sent', { timeout: 20_000 });
      });

  await test.step('4. Board: Red zone; the doctor takes the patient', async () => {
    await say('4. Board: the patient is in the Red zone, with who triaged them; the doctor takes the patient');
    await rail(doctor.page).getByRole('link', { name: 'Board' }).click();
    const open = boardLink(doctor.page, token);
    const row = boardRow(doctor.page, token);
    // In the Red zone: the Red filter keeps it, and the row says who triaged.
    await doctor.page.getByRole('button', { name: /^Red/ }).click();
    await expect(open).toBeVisible({ timeout: 15_000 });
    await expect(row).toContainText('by Doctor S01');
    await shot(doctor, '4a-board-red');
    await doctor.page.getByRole('button', { name: /^All/ }).click();
    await open.click();
    await expect(doctor.page.getByRole('heading', { name })).toBeVisible();
    await doctor.page.getByRole('button', { name: /^I'm taking this patient/ }).click();
    await shot(doctor, '4b-patient-taken');
    await rail(doctor.page).getByRole('link', { name: 'Board' }).click();
    // "With": the doctor who took the patient, in the last column.
    await expect(row.getByRole('cell').last()).toContainText('Doctor S01', { timeout: 15_000 });
    await row.scrollIntoViewIfNeeded();
    await shot(doctor, '4c-board-with');
  });

  const wallTile = wall.page
    .getByRole('region', { name: 'Red', exact: true })
    .getByTestId('tile')
    .filter({ has: wall.page.getByText(token, { exact: true }) });

  await test.step('5. Wall board: the nurses\' station TV shows the patient in Red', async () => {
    await say('5. Staff wall board (nurses\' station TV): the patient is in the Red group, updated live');
    await expect(wallTile).toBeVisible({ timeout: 20_000 });
    await shot(wall, '5-wall-red');
  });

  await test.step('6. Patient page: the doctor records the disposition', async () => {
    await say('6. Patient page: the doctor records the disposition: admitted to the ward');
    await boardLink(doctor.page, token).click();
    await expect(doctor.page.getByRole('heading', { name })).toBeVisible();
    await doctor.page.getByRole('radio', { name: 'Admitted · ward', exact: true }).click();
    await shot(doctor, '6a-disposition');
    await doctor.page.getByRole('button', { name: /^Record: Admitted/ }).click();
    await expect(doctor.page.getByTestId('disposition')).toContainText('Admitted', { timeout: 15_000 });
    await shot(doctor, '6b-recorded');
  });

  await test.step('7. The patient leaves the board and the wall board', async () => {
    await say('7. Disposition recorded: the patient leaves the board and the wall board on every device');
    await expect(wallTile).toHaveCount(0, { timeout: 20_000 });
    await shot(wall, '7-wall-after');
    await rail(doctor.page).getByRole('link', { name: 'Board' }).click();
    await expect(boardLink(doctor.page, token)).toHaveCount(0, { timeout: 15_000 });
    await shot(doctor, '7-board-after');
  });

  const video = await test.step('8. Seven-site overview: the trial coordinator\'s counts', async () => {
    const overview = await device(browser, 'Overview', 'laptop', 'Coordinator', { width: 1440, height: 900 });
    await stage?.show(2, overview);
    await say('8. Seven-site overview (trial coordinator): arrivals, door-to-triage and the stepped wedge, live');
    await expect(overview.page).toHaveURL(/\/overview$/);
    await expect(
      overview.page.getByRole('banner').getByRole('heading', { level: 1, name: 'Seven-site overview' }),
    ).toBeVisible();
    await expect(overview.page.getByText('Loading the seven sites')).toHaveCount(0, { timeout: 20_000 });
    await expect(overview.page.getByRole('region', { name: /Sites today/ })).toContainText('S01');
    await shot(overview, '8-overview');
    await dwell(4000);
    const video = await stage?.stop();
    await overview.context.close();
    return video;
  });
  if (video && videoFile) {
    const { copyFileSync } = await import('node:fs');
    copyFileSync(video, videoFile);
  }
  for (const d of [desk, nurse, doctor, wall]) await d.context.close();
});
