import { expect, test } from '@playwright/test';
import { NOW, agoFrom, istDate, startClock } from './clock';
import { openWall, wall, wallApi } from './wall-board-data';

/**
 * Just after midnight IST (ADR 0024 §4): an arrival from before midnight carries yesterday's date, one from after does
 * not, and both stay on the wall. Pins the edge that broke CI when real-clock fixtures crossed midnight; the other wall
 * tests run at a fixed noon (e2e/clock.ts) so they never do.
 */
const MIDNIGHT = Date.parse(
  `${new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(NOW)}T00:05:00+05:30`,
);

test('at 00:05 IST a token from 23:55 shows its date, one from 00:01 does not, and both are on the wall', async ({
  page,
}) => {
  test.skip(test.info().project.name !== 'tv-1920', 'the TV');
  await startClock(page, MIDNIGHT);
  await openWall(
    page,
    wallApi([
      wall({ token: '201', zone: 'yellow', arrivedAt: agoFrom(MIDNIGHT, 10) }),
      wall({ token: '202', zone: 'yellow', arrivedAt: agoFrom(MIDNIGHT, 4) }),
    ]),
  );

  const tiles = page.getByTestId('tile');
  await expect(tiles).toHaveCount(2);
  await expect(tiles.filter({ hasText: '201' })).toContainText(istDate(10, MIDNIGHT));
  await expect(tiles.filter({ hasText: '202' }).locator('.tok-day')).toHaveCount(0);
  await expect(page.getByTestId('census')).toHaveText('2 in department');
});
