import AxeBuilder from '@axe-core/playwright';
import { type Page, expect, test } from '@playwright/test';
import { FakeApi, FakeHub, sessionFor, signIn } from './fake-api';
import { openWall, wallApi } from './wall-board-data';

// Accessibility gate (step 1.12, N7): every main screen has no serious or critical axe violation (WCAG 2.1 A and AA rules).
const scan = async (page: Page) => {
  const { violations } = await new AxeBuilder({ page })
    .withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa'])
    .analyze();
  return (
    violations
      .filter((v) => v.impact === 'serious' || v.impact === 'critical')
      // Known exception: the top bar's person button shows only initials on a tablet; its accessible name is the full
      // "name · role · device · shift end" sentence on purpose (the tooltip says the same). Nothing else is excused.
      .map((v) =>
        v.id === 'label-content-name-mismatch'
          ? {
              ...v,
              nodes: v.nodes.filter((n) => !n.target.join(' ').includes('data-testid="person"')),
            }
          : v,
      )
      .filter((v) => v.nodes.length > 0)
      .map((v) => `${v.id} (${v.nodes.length}): ${v.nodes[0]?.target.join(' ')}`)
  );
};

async function staff(page: Page, role: string, heading: RegExp) {
  const api = new FakeApi(sessionFor(role));
  await api.attach(page);
  await new FakeHub().attach(page, api);
  await signIn(page);
  await expect(page.getByRole('heading', { level: 1, name: heading })).toBeVisible();
  await page.waitForLoadState('networkidle');
}

test.describe('accessibility (axe, WCAG 2.1 AA)', () => {
  test('sign-in', async ({ page }) => {
    await new FakeApi(sessionFor('Nurse')).attach(page);
    await page.goto('/signin');
    await page.waitForLoadState('networkidle');
    expect(await scan(page)).toEqual([]);
  });

  for (const [role, heading] of [
    ['DEO', /Registration/],
    ['Nurse', /Triage/],
    ['Doctor', /./],
  ] as const) {
    test(`${role} home screen`, async ({ page }) => {
      await staff(page, role, heading);
      expect(await scan(page)).toEqual([]);
    });
  }

  test('staff wall board', async ({ page }) => {
    await openWall(page, wallApi());
    await expect(page.getByTestId('live')).toHaveText('Live');
    expect(await scan(page)).toEqual([]);
  });
});
