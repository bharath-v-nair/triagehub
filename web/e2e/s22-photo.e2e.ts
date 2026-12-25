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
  await send(page).click();
  await expect(page.getByText('5 of 5 to check')).toBeVisible();
  // Nothing is in the form yet.
  await expect(page.getByRole('textbox', { name: 'Age' })).toHaveValue('');
  await expect(page.getByRole('checkbox', { name: 'Chest pain', exact: true })).not.toBeChecked();
  await expect(page.getByText('The zone. The photo reader never reads it.')).toBeVisible();
  await expect(page.getByText('SBP. Not read for certain, left empty.')).toBeVisible();
  await expect(page.getByText('Box “Fever”. Not read for certain, left empty.')).toBeVisible();

  await page.getByRole('button', { name: 'Right: Date, 3 Aug 2026' }).click();
  await expect(
    page.getByRole('button', { name: 'Right: Time of examination, 10:12' }),
  ).toBeFocused();
  await page.keyboard.press('Enter');
  await page.keyboard.press('Enter');
  await page.getByLabel(/^Form number/).fill('p-1');
  await page.getByRole('button', { name: 'Save, next form' }).click();
  await expect(
    page.getByText('2 readings of the photo still need your answer: right or wrong.'),
  ).toBeVisible();
  expect(api.sent('POST', '/paper/forms')).toHaveLength(0);

  await page.getByRole('button', { name: /^Wrong: SpO₂/ }).click();
  await page.getByRole('button', { name: 'Right: Ticked box, Chest pain' }).click();
  await expect(page.getByLabel(/^SpO₂/)).toHaveValue('');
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
  // The next form starts without the old photo.
  await expect(page.getByText('Start from a photo')).toBeVisible();
});

test('the cover is part of the picture that is sent, and the camera data is not', async ({
  page,
}) => {
  const api = await open(page);
  await choose(page);
  const canvas = page.locator('canvas');
  const box = (await canvas.boundingBox())!;
  expect(await pixel(page, 70, 10)).not.toEqual([0, 0, 0]);
  await page.mouse.move(box.x + box.width * 0.6, box.y + box.height * 0.08);
  await page.mouse.down();
  await page.mouse.move(box.x + box.width * 0.8, box.y + box.height * 0.12);
  await page.mouse.up();
  expect(await pixel(page, 70, 10)).toEqual([0, 0, 0]);

  // By keyboard as well.
  await page.getByText('Move the cover with the keyboard').click();
  await page.getByLabel('Left edge').fill('10');
  expect(await pixel(page, 15, 10)).toEqual([0, 0, 0]);
  expect(await pixel(page, 70, 10)).not.toEqual([0, 0, 0]);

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
  await send(page).click();
  await expect(page.getByText(/^The photo reader gave no answer/)).toBeVisible();
  await expect(page.getByLabel(/^Form number/)).toBeEditable();

  await page.getByRole('button', { name: 'Remove the photo' }).click();
  await page.getByLabel('Choose a photo').setInputFiles({
    name: 'note.jpg',
    mimeType: 'image/jpeg',
    buffer: Buffer.from('no picture'),
  });
  await expect(page.getByText(/^This file is no photo/)).toBeVisible();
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
        if (step === 'cover') await choose(page);
        else {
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
    }
  });
}
