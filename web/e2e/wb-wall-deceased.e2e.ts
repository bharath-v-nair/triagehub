import { expect, test } from '@playwright/test';
import { ago, department, openWall, wall, wallApi } from './wall-board-data';
import { startClock } from './clock';

// One fixed noon IST, never the real clock (e2e/clock.ts).
test.beforeEach(({ page }) => startClock(page));

/**
 * ADR 0027 §8 on the staff wall board: a body still in the ED is one count line, never a tile and never in a zone count;
 * a decided patient's quiet note pill keeps its icon and an outline (7:1 rule, W9 follow-up).
 */
for (const [w, h] of [
  [1920, 1080],
  [3840, 2160],
] as const) {
  test(`a recorded death is one line, not a tile, and the note pill has an outline and icon (${w}×${h})`, async ({
    page,
  }) => {
    await page.setViewportSize({ width: w, height: h });
    const items = [
      ...department(),
      wall({
        token: '081',
        zone: 'black',
        status: 'decided',
        stage: 'decided',
        decision: 'died_in_ed',
        decidedAt: ago(25),
      }),
      wall({
        token: '082',
        zone: 'black',
        status: 'decided',
        stage: 'decided',
        decision: 'brought_dead',
        decidedAt: ago(5),
      }),
      wall({
        token: '083',
        zone: 'yellow',
        status: 'decided',
        stage: 'decided',
        decision: 'admitted',
        decidedAt: ago(130),
      }),
    ];
    await openWall(page, wallApi(items));
    await page.getByTestId('live').waitFor();

    await expect(page.getByTestId('deceased')).toHaveText(
      '2 deceased · bodies in the ED · not counted above',
    );
    // Neither body is a tile.
    await expect(page.getByText(/^08[12]$/)).toHaveCount(0);

    const note = page.locator('.pill', { hasText: 'Waiting for bed' }).first();
    await expect(note.locator('svg')).toHaveCount(1);
    const border = await note.evaluate((el) => getComputedStyle(el).borderTopStyle);
    expect(border).not.toBe('none');
    // A wrapped note keeps its words inside the outline: the radius stays under half a line.
    const radius = await note.evaluate((el) =>
      parseFloat(getComputedStyle(el).borderTopLeftRadius),
    );
    const fontSize = await note.evaluate((el) => parseFloat(getComputedStyle(el).fontSize));
    expect(radius).toBeLessThanOrEqual(fontSize * 0.6);

    if (process.env['SCREENSHOTS'] && w === 1920)
      await page.screenshot({
        path: `docs/screenshots/wall-deceased-${test.info().project.name}.png`,
      });
  });
}
