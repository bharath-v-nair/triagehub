import type { Page } from '@playwright/test';

/**
 * The board and wall tests' "now": noon IST of today's IST date, never the real clock. A token from an earlier IST day
 * shows its date (ADR 0024 §4), so arrivals counted back from the real clock changed on screen when CI ran just after
 * midnight IST. Counted back from noon they stay on one IST day. `E2E_NOW` (an ISO time) moves it to check an edge.
 */
const istToday = new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(Date.now());
export const NOW = Date.parse(process.env['E2E_NOW'] ?? `${istToday}T12:00:00+05:30`);
export const MIN = 60_000;

/** `min` minutes before (or after, with `inMin`) the given moment, as the API sends it. */
export const agoFrom = (t: number, min: number) => new Date(t - min * MIN).toISOString();
export const ago = (min: number) => agoFrom(NOW, min);
export const inMin = (min: number) => agoFrom(NOW, -min);

/** "13 Nov": the date the screens print beside a token `min` minutes old. */
export const istDate = (min: number, t = NOW) =>
  new Intl.DateTimeFormat('en-GB', {
    timeZone: 'Asia/Kolkata',
    day: 'numeric',
    month: 'short',
  }).format(t - min * MIN);

const started = new WeakSet<Page>();
/** Start the page's clock at `t` (default NOW) before it loads; time then runs at normal speed. Once per page. */
export async function startClock(page: Page, t = NOW) {
  if (started.has(page)) return;
  started.add(page);
  await page.clock.install({ time: t });
}
