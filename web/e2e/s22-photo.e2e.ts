import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { smallText } from './text-size';

/** S22, a photo of a paper form becomes proposals (ADR 0051): the name is covered, and every reading needs an answer. */
const EXAMPLE = resolve(__dirname, '../public/paper-examples/example-1.jpg');
const CALL = '01930000-0000-7000-8000-0000000000c1';
const READ = {
  callId: CALL,
  outcome: 'read',
  proposals: [
    { field: 'day', value: '2026-08-03', unit: null },
    { field: 'examinedAt', value: '10:12', unit: null },
    { field: 'age', value: '54', unit: 'years' },
    { field: 'spo2', value: '93', unit: null },
  ],
  boxes: ['chest_pain'],
  unreadable: ['systolicBp'],
  unsureBoxes: ['fever'],
};

async function open(page: Page, on = true) {
  const api = new FakeApi({ ...sessionFor('DEO', 'Test DEO'), deviceKind: 'desk' });
  api.answers.set('GET /paper/forms', () => ({
    status: 200,
    body: { period: { from: '2026-07-01', to: '2026-09-30' }, counts: {}, forms: [] },
  }));
  api.answers.set('GET /ai/features', () => ({
    status: 200,
    body: {
      features: [{ feature: 'paper-photo', enabled: true }],
      voice: { microphone: false, examples: [] },
      paperPhoto: { allowed: on, examples: true },
    },
  }));
  api.answers.set('POST /paper/photo/read', () => ({ status: 200, body: READ }));
  api.answers.set(`POST /ai/calls/${CALL}/reviews`, () => ({ status: 201, body: {} }));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await page.getByRole('link', { name: 'Paper forms' }).click();
  await page.getByRole('button', { name: 'Key in a form' }).click();
  await page.getByLabel(/^Form number/).waitFor();
  return api;
}

const choose = (page: Page) => page.getByLabel('Choose a photo').setInputFiles(EXAMPLE);
const send = (page: Page) => page.getByRole('button', { name: 'The name is covered: read it' });

/** A cover from one point of the picture to another, in hundredths of its size. */
async function cover(page: Page, x1: number, y1: number, x2: number, y2: number) {
  const box = (await page.locator('canvas').boundingBox())!;
  await page.mouse.move(box.x + (box.width * x1) / 100, box.y + (box.height * y1) / 100);
  await page.mouse.down();
  await page.mouse.move(box.x + (box.width * x2) / 100, box.y + (box.height * y2) / 100);
  await page.mouse.up();
}
const NAME = [8, 4, 50, 9] as const;

/** The colour of a point of the picture, in hundredths of its size. */
const pixel = (page: Page, x: number, y: number) =>
  page.locator('canvas').evaluate(
    (c: HTMLCanvasElement, at) => {
      const p = c.getContext('2d')!;
      return [...p.getImageData((c.width * at.x) / 100, (c.height * at.y) / 100, 1, 1).data].slice(
        0,
        3,
      );
    },
    { x, y },
  );

test('each reading is answered before the form can be saved, and the zone is never proposed', async ({
  page,
}) => {
  const api = await open(page);
  api.answers.set('POST /paper/forms', () => ({
    status: 201,
    body: { id: CALL, status: 'entered', writtenZone: 'red', ruleZone: 'red' },
  }));
  await choose(page);
  await cover(page, ...NAME);
  await send(page).click();
  await expect(page.getByText('5 of 5 to check')).toBeVisible();
  // Nothing is in the form yet.
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('');
  await expect(page.getByRole('checkbox', { name: 'Chest pain', exact: true })).not.toBeChecked();
  await expect(page.getByText('The zone. The photo reader never reads it.')).toBeVisible();
  await expect(page.getByText('SBP. Not read for certain, left empty.')).toBeVisible();
  await expect(page.getByText('Box “Fever”. Not read for certain, left empty.')).toBeVisible();

  await page.getByRole('button', { name: 'Right: Date, 3 Aug 2026' }).click();
  // A second Enter confirms nothing: the next reading has to be looked at first.
  await page.keyboard.press('Enter');
  await expect(page.getByText('4 of 5 to check')).toBeVisible();
  await page.keyboard.press('Tab');
  await page.keyboard.press('Enter');
  await page.getByRole('button', { name: /^Right: Age/ }).click();
  // An answer can be changed, and its value leaves the form.
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('54');
  await page.getByRole('button', { name: /^Change: Age/ }).click();
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('');
  await page.getByRole('button', { name: /^Right: Age/ }).click();
  await page.getByLabel(/^Form number/).fill('p-1');
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect(
    page.getByText('2 readings of the photo still need your answer: right or wrong.'),
  ).toBeVisible();
  expect(api.sent('POST', '/paper/forms')).toHaveLength(0);

  await page.getByRole('button', { name: /^Wrong: SpO₂/ }).click();
  await page.getByRole('button', { name: 'Right: Ticked box, Chest pain' }).click();
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('');
  await expect(page.getByText('All checked: 4 in the form below, 1 to type.')).toBeVisible();
  await expect(page.getByText('SpO₂. You said it was read wrong.')).toBeVisible();
  await page.getByLabel(/^SpO₂/).fill('95');
  await page.getByLabel('Zone on the form').selectOption('red');
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect(page.getByText('Form P-1 saved.')).toBeVisible();

  expect(api.sent('POST', '/paper/forms')[0].body).toEqual({
    formNo: 'P-1',
    otherPatient: false,
    photoCallId: CALL,
    values: {
      day: '2026-08-03',
      examinedAt: '2026-08-03T10:12:00+05:30',
      ageMonths: 648,
      spo2: 95,
      ticked: ['chest_pain'],
      zone: 'red',
    },
  });
  expect(api.sent('POST', `/ai/calls/${CALL}/reviews`)[0].body).toEqual({
    fields: [
      { field: 'day', decision: 'accepted' },
      { field: 'examinedAt', decision: 'accepted' },
      { field: 'age', decision: 'accepted' },
      { field: 'spo2', decision: 'rejected' },
      { field: 'ticked', decision: 'accepted' },
    ],
  });
  // Without this header the server refuses the record, and nobody would see it.
  expect(api.sent('POST', `/ai/calls/${CALL}/reviews`)[0].headers['idempotency-key']).toBeTruthy();
  // The next form starts without the old photo.
  await expect(page.getByText('Start from a photo')).toBeVisible();
});

test('the cover is part of the picture that is sent, and the camera data is not', async ({
  page,
}) => {
  const api = await open(page);
  await choose(page);
  await expect(page.getByRole('button', { name: 'Cover the name first' })).toBeDisabled();
  expect(await pixel(page, 70, 10)).not.toEqual([0, 0, 0]);
  await cover(page, 60, 8, 80, 12);
  await cover(page, 10, 20, 30, 24);
  // The second cover leaves the first one where it is.
  expect(await pixel(page, 70, 10)).toEqual([0, 0, 0]);
  expect(await pixel(page, 20, 22)).toEqual([0, 0, 0]);
  await page.getByRole('button', { name: 'Undo last cover' }).click();
  expect(await pixel(page, 20, 22)).not.toEqual([0, 0, 0]);

  // By keyboard as well.
  await page.getByText('Cover with the keyboard').click();
  await page.getByRole('button', { name: 'Add a cover' }).click();
  await page.getByLabel('Top edge').fill('50');
  expect(await pixel(page, 20, 52)).toEqual([0, 0, 0]);
  expect(await pixel(page, 70, 10)).toEqual([0, 0, 0]);

  // With drawing off, a finger moves the picture.
  await page.getByRole('button', { name: 'Drawing: on' }).click();
  await cover(page, 60, 30, 80, 34);
  expect(await pixel(page, 70, 32)).not.toEqual([0, 0, 0]);

  await send(page).click();
  await expect(page.getByText('5 of 5 to check')).toBeVisible();
  const body = api.sent('POST', '/paper/photo/read')[0].body as { photo: string };
  const sent = Buffer.from(body.photo, 'base64');
  expect(sent.length).toBeLessThanOrEqual(700_000);
  expect(sent.subarray(0, 2).toString('hex')).toBe('ffd8');
  expect(sent.includes('Exif')).toBe(false);
});

test('an example is sent as it is, because its answer belongs to exactly that file', async ({
  page,
}) => {
  const api = await open(page);
  await page.getByRole('button', { name: 'Example form 1' }).click();
  await page.getByRole('button', { name: 'Read this form' }).click();
  await expect(page.getByText('5 of 5 to check')).toBeVisible();
  const { photo } = api.sent('POST', '/paper/photo/read')[0].body as { photo: string };
  expect(photo).toBe(readFileSync(EXAMPLE).toString('base64'));
});

test('a removed photo takes its values with it, after a question', async ({ page }) => {
  const api = await open(page);
  await choose(page);
  await cover(page, ...NAME);
  await send(page).click();
  await page.getByRole('button', { name: /^Right: Age/ }).click();
  await page.getByLabel(/^SpO₂/).fill('97');
  await page.getByRole('button', { name: 'Remove the photo' }).click();
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('54');
  await page.getByRole('button', { name: 'Remove it and its 1 value' }).click();
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('');
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('97');
  await expect(page.getByText('Start from a photo')).toBeVisible();

  // The person has seen the readings: the entry still says that it began with a photo.
  await page.getByLabel(/^Form number/).fill('p-2');
  await page.getByLabel('Date', { exact: true }).fill('2026-08-03');
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect
    .poll(() => api.sent('POST', '/paper/forms')[0]?.body)
    .toMatchObject({ photoCallId: CALL });
});

test('no answer, or no reader at all, leaves the form as it was', async ({ page }) => {
  const api = await open(page);
  api.answers.set('POST /paper/photo/read', () => ({
    status: 200,
    body: {
      ...READ,
      outcome: 'unavailable',
      proposals: [],
      boxes: [],
      unreadable: [],
      unsureBoxes: [],
    },
  }));
  await choose(page);
  await cover(page, ...NAME);
  await send(page).click();
  await expect(page.locator('.beside')).toHaveText(/^The photo reader gave no answer/);
  await expect(page.getByLabel(/^Form number/)).toBeEditable();

  await page.getByRole('button', { name: 'Remove the photo' }).click();
  await page.getByLabel('Choose a photo').setInputFiles({
    name: 'note.jpg',
    mimeType: 'image/jpeg',
    buffer: Buffer.from('no picture'),
  });
  await expect(page.getByText(/^This file is no photo/)).toBeVisible();
});

test('a blurred photo is not sent: the panel asks for a new one, and a sharper one goes on', async ({
  page,
}) => {
  const api = await open(page);
  const photo = (name: string) =>
    page.getByLabel('Choose a photo').setInputFiles(resolve(__dirname, 'fixtures', name));
  // The two made-up forms of the evaluation: the model invented seven values on the first, and read the second.
  await photo('form-blurred.jpg');
  await expect(page.getByText('This photo is too blurred')).toBeVisible();
  await expect(page.locator('canvas')).toHaveCount(0);
  await expect(page.getByRole('textbox', { name: 'Age' })).toBeEditable();
  await photo('form-slightly-blurred.jpg');
  await expect(page.locator('canvas')).toBeVisible();
  await expect(page.getByText('This photo is too blurred')).toHaveCount(0);
  expect(api.received.filter((r) => r.path.endsWith('/photo/read'))).toHaveLength(0);
});

test('where photos are not allowed there is no photo panel', async ({ page }) => {
  await open(page, false);
  await expect(page.getByText('Start from a photo')).toHaveCount(0);
});

for (const width of [390, 1366]) {
  test(`at ${width} px it fits, and passes the accessibility check in light and dark`, async ({
    page,
  }) => {
    await open(page);
    await page.setViewportSize({ width, height: 900 });
    for (const colorScheme of ['light', 'dark'] as const) {
      await page.evaluate(
        (dark) => document.documentElement.classList.toggle('dark', dark),
        colorScheme === 'dark',
      );
      for (const step of ['cover', 'check'] as const) {
        if (step === 'cover') {
          await choose(page);
          await cover(page, ...NAME);
        } else {
          await send(page).click();
          await expect(page.getByText('5 of 5 to check')).toBeVisible();
          await page.getByRole('button', { name: /^Right: Date/ }).click();
        }
        const { violations } = await new AxeBuilder({ page }).include('th-paper-photo').analyze();
        expect(violations).toEqual([]);
        expect(await smallText(page.locator('th-paper-photo'))).toEqual([]);
        const wide = await page.locator('th-paper-photo').evaluate((screen) => {
          const edge = screen.getBoundingClientRect().left + screen.clientWidth;
          return [...screen.querySelectorAll('*')]
            .filter((e) => !e.closest('.photo') && e.getBoundingClientRect().right > edge + 1)
            .map((e) => `${e.tagName}.${e.className}`);
        });
        expect(wide).toEqual([]);
        if (process.env['SHOTS'])
          await page.screenshot({
            path: `${process.env['SHOTS']}/s22-photo-${step}-${colorScheme}-${width}.png`,
          });
      }
      await page.getByRole('button', { name: 'Remove the photo' }).click();
      await page.getByRole('button', { name: /^Remove it and/ }).click();
    }
  });
}
