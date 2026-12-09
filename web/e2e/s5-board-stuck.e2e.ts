import { randomUUID } from 'node:crypto';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, sessionFor, signIn } from './fake-api';

/**
 * ADR 0024 on the workstation board (S5): arrivals open over 24 h get their own group at the bottom, waits read in hours or
 * days, an untriaged wait past 10 min needs action, and an earlier day's token shows its date.
 */
const MIN = 60_000;
const DAY = 24 * 60;
const ago = (min: number) => new Date(Date.now() - min * MIN).toISOString();
const istDate = (min: number) =>
  new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Kolkata',
    day: 'numeric',
    month: 'short',
  }).format(Date.now() - min * MIN);

function item(token: string, zone: string | null, o: Record<string, unknown> = {}) {
  return {
    arrivalId: randomUUID(),
    token,
    displayName: `Synthetic patient ${token}`,
    ageYears: 40,
    sex: 'female',
    mainComplaint: 'Fever',
    zone,
    arrivedAt: ago(5),
    waitingMinutes: 5,
    timerState: 'on_time',
    stage: zone ? 'triaged' : 'registered',
    version: 1,
    ...o,
  };
}

async function board(page: Page, items: ReturnType<typeof item>[]) {
  const api = new FakeApi(sessionFor('Doctor', 'Dr Test Doctor'));
  api.board = items;
  await api.attach(page);
  await signIn(page);
  return api;
}

const old = (token: string, zone: string | null, min: number) =>
  item(token, zone, {
    arrivedAt: ago(min),
    timerState: zone ? 'overdue' : 'on_time',
    nextRetriageDueAt: zone ? ago(37899) : null,
  });

test.describe('S5 board: open over 24 h, long waits, untriaged waits, old tokens (ADR 0024)', () => {
  test('arrivals open over 24 h sit in their own group at the bottom with their age; a Red stays in Red', async ({
    page,
  }) => {
    await board(page, [
      item('041', 'yellow', { arrivedAt: ago(20) }),
      item('042', 'green', { arrivedAt: ago(170) }),
      old('090', 'yellow', 26 * DAY + 40),
      old('091', 'green', 3 * DAY),
      old('092', null, DAY + 30),
      old('101', 'red', 26 * DAY + 32),
      item('101', 'green'),
      item('118', null, { arrivedAt: ago(118) }),
    ]);

    const rows = page.getByTestId('board-row');
    await expect(rows).toHaveCount(5);
    // A real heading (screen readers list it), not text inside the disclosure's button.
    await expect(
      page.getByRole('heading', { level: 2, name: 'Open over 24 h: check if still here' }),
    ).toHaveCount(1);
    const stuck = page.getByTestId('stuck-group');
    await expect(stuck).toContainText('Open over 24 h: check if still here');
    await expect(page.getByTestId('stuck-count')).toHaveText('3');
    // Closed by default, so a flood never pushes the zones off screen; one click lists each with its age.
    await expect(page.getByTestId('stuck-row').first()).toBeHidden();
    await stuck.getByText('Open over 24 h: check if still here').click();
    await expect(page.getByTestId('stuck-row')).toHaveText([
      new RegExp(`090\\s*${istDate(26 * DAY + 40)}.*open 26 d`),
      new RegExp(`091\\s*${istDate(3 * DAY)}.*open 3 d`),
      new RegExp(`092\\s*${istDate(DAY + 30)}.*open 1 d`),
    ]);
    // The group is below the zones, and nobody in it is in "Needs doctor now" or the "All" count.
    const below = await page.evaluate(() => {
      const table = document.querySelector('.bt')!.getBoundingClientRect().bottom;
      return (
        document.querySelector('[data-testid="stuck-group"]')!.getBoundingClientRect().top >= table
      );
    });
    expect(below).toBe(true);
    await expect(page.getByTestId('needs-row').filter({ hasText: /^09[012]/ })).toHaveCount(0);
    await expect(page.getByRole('button', { name: /^All/ })).toContainText('5');

    // Fail safe: the Red open 26 days stays in Red, dated, labelled and pinned as not seen.
    const red = rows.filter({ hasText: istDate(26 * DAY + 32) });
    await expect(red).toHaveClass(/zr-red/);
    await expect(red.getByTestId('open-long')).toHaveText('open 26 d · check');
    await expect(red.getByTestId('status-chip')).toContainText('26 d over');
    await expect(page.getByTestId('needs-row').first()).toContainText(
      new RegExp(`101\\s*${istDate(26 * DAY + 32)}`),
    );
    // Search finds a set-aside arrival too: the group opens on the match and says so (a nurse closing one who left).
    await stuck.locator('summary').click();
    await expect(page.getByTestId('stuck-row').first()).toBeHidden();
    await page.getByLabel('Find token or name').fill('090');
    await expect(page.getByTestId('stuck-row')).toHaveCount(1);
    await expect(page.getByTestId('stuck-row')).toBeVisible();
    await expect(page.getByText('1 in "Open over 24 h" below')).toBeVisible();
    await page.getByLabel('Find token or name').fill('');

    // Long waits in hours, never thousands of minutes.
    await expect(rows.filter({ hasText: '042' })).toContainText('2 h 50');
    expect(await page.locator('body').innerText()).not.toMatch(/\d{4,}\s*min/);
    if (process.env['SCREENSHOTS'])
      await page.screenshot({
        path: `docs/screenshots/s5-board-stuck-${test.info().project.name}.png`,
        fullPage: true,
      });
  });

  test('an untriaged patient after 10 min is "Triage overdue", violet, and counted against the triage target', async ({
    page,
  }) => {
    await board(page, [
      item('118', null, { arrivedAt: ago(118) }),
      item('119', null, { arrivedAt: ago(3) }),
      item('120', 'green', { arrivedAt: ago(3) }),
    ]);

    const late = page.getByTestId('board-row').filter({ hasText: '118' });
    await expect(late.getByTestId('status-chip')).toHaveText('Triage overdue 108 min');
    await expect(late).toHaveAttribute('data-act', 'true');
    await expect(
      page.getByTestId('board-row').filter({ hasText: '119' }).getByTestId('status-chip'),
    ).toHaveCount(0);
    await expect(page.getByTestId('group-head').first()).toHaveText(
      /Not triaged\s*2\s*target 10 min\s*1 over target/,
    );
    // A nurse acts, not a doctor: not in "Needs doctor now"; still counted when a filter leaves it out.
    await expect(page.getByTestId('needs-row')).toHaveCount(0);
    await page.getByRole('button', { name: /^Green/ }).click();
    await expect(page.getByTestId('outside-filter')).toContainText(
      '1 outside this filter need action',
    );
  });
});
