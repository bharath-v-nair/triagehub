// ECharts with the generated light/dark themes. Every chart has a text summary and a table
// toggle (design brief); the canvas itself is hidden from screen readers in favour of those.
import { echartsThemes } from '../tokens/echarts-theme.js';

const { echarts } = window;
echarts.registerTheme('triagehub-light', echartsThemes.light);
echarts.registerTheme('triagehub-dark', echartsThemes.dark);

export const palette = (ctx) => echartsThemes[ctx.theme];
export const css = (name) => getComputedStyle(document.documentElement).getPropertyValue(`--${name}`).trim();

export function chart(id, ctx, option) {
  const el = document.getElementById(id);
  if (!el) return null;
  const c = echarts.init(el, `triagehub-${ctx.theme}`, { renderer: 'svg' });
  c.setOption({ animation: false, aria: { enabled: false }, ...option });
  el.querySelector('svg')?.setAttribute('aria-hidden', 'true');
  return c;
}
