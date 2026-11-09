// Generates the theme files from tokens/tokens.json:
//   tokens.css           CSS variables (spartan/ui names + TriageHub groups), light, dark and densities
//   tailwind-theme.css   Tailwind v4 @theme mapping onto those variables
//   ag-grid-theme.js     AG Grid Theming API params that read the same variables
//   echarts-theme.js     ECharts light and dark themes (canvas needs resolved colours)
//   tokens.js            zone labels and icons for scripts
import { readFileSync, writeFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';

const root = new URL('../', import.meta.url);
const OUT = 'tokens/generated';
const HEADER = '/* Generated from tokens/tokens.json by scripts/build-tokens.mjs. Do not edit. */\n';

const kebab = (s) => s.replace(/([a-z0-9])([A-Z])/g, '$1-$2').toLowerCase();

// Flatten one theme's colours into [cssVarName, value] pairs.
function colourVars(c) {
  const vars = [];
  for (const [k, v] of Object.entries(c)) {
    if (typeof v === 'string') vars.push([k, v]);
  }
  for (const [zone, parts] of Object.entries(c.zone)) {
    for (const [part, v] of Object.entries(parts)) vars.push([`zone-${zone}-${part}`, v]);
  }
  for (const group of ['timer', 'alert']) {
    for (const [name, parts] of Object.entries(c[group])) {
      for (const [part, v] of Object.entries(parts)) vars.push([`${group}-${kebab(name)}-${part}`, v]);
    }
  }
  c.site.forEach((v, i) => vars.push([`site-${i + 1}`, v]));
  for (const [k, v] of Object.entries(c.chart)) vars.push([`chart-${kebab(k)}`, v]);
  vars.push(['destructive', c.alert.critical.fill], ['destructive-foreground', c.alert.critical.ink]);
  return vars;
}

const block = (selector, pairs, raw = []) =>
  `${selector} {\n${[...raw, ...pairs.map(([k, v]) => `--${k}: ${v};`)].map((l) => `  ${l}`).join('\n')}\n}\n`;

function tokensCss(t) {
  const base = [
    ['font-sans', t.font.sans],
    ['font-malayalam', t.font.malayalam],
    ['font-mono', t.font.mono],
    ['radius', `${t.radius.md}px`],
    ['radius-sm', `${t.radius.sm}px`],
    ['radius-lg', `${t.radius.lg}px`],
    ['space-base', `${t.space.base}px`],
    ...Object.entries(t.motion.duration).map(([k, v]) => [`duration-${k}`, `${v}ms`]),
    ['ease', t.motion.easing],
    ...Object.entries(t.motion.hold).map(([k, v]) => [`hold-${k}`, `${v}ms`]),
    ...Object.entries(t.type).map(([k, v]) => [`text-${k}`, v]),
    ['icon-size', `${t.icon.size}px`],
    ['icon-stroke', String(t.icon.stroke)],
  ];
  // A number is pixels (or vh for the display's *Vh keys); a string is a CSS value as written (the fluid clamp()s).
  const density = (d) => Object.entries(d).map(([k, v]) =>
    [`density-${kebab(k)}`, typeof v === 'string' ? v : k.endsWith('Vh') ? `${v}vh` : `${v}px`]);
  return HEADER
    + block(':root', [...base, ...colourVars(t.color.light), ...density(t.density.compact)], ['color-scheme: light;'])
    + block(':root.dark,\n[data-theme="dark"]', colourVars(t.color.dark), ['color-scheme: dark;'])
    + Object.entries(t.density).map(([name, d]) => block(`[data-density="${name}"]`, density(d))).join('');
}

function tailwindCss(t) {
  const names = colourVars(t.color.light).map(([k]) => k);
  const colour = names.map((k) => {
    const zone = k.match(/^zone-(\w+)-fill$/);
    return zone ? [`color-zone-${zone[1]}`, `var(--${k})`] : [`color-${k}`, `var(--${k})`];
  });
  return HEADER + block('@theme inline', [
    ...colour,
    ['font-sans', 'var(--font-sans)'],
    ['font-malayalam', 'var(--font-malayalam)'],
    ['font-mono', 'var(--font-mono)'],
    ['radius-sm', 'var(--radius-sm)'],
    ['radius-md', 'var(--radius)'],
    ['radius-lg', 'var(--radius-lg)'],
    ['spacing', 'calc(var(--space-base) * 1)'],
    ...Object.keys(t.type).map((k) => [`text-${k}`, `var(--text-${k})`]),
    ['ease-out', 'var(--ease)'],
  ]);
}

function agGridJs(t) {
  const params = {
    fontFamily: 'var(--font-sans)',
    fontSize: 'var(--density-body)',
    headerFontSize: 'var(--density-small)',
    headerFontWeight: 600,
    backgroundColor: 'var(--card)',
    foregroundColor: 'var(--foreground)',
    headerBackgroundColor: 'var(--muted)',
    headerTextColor: 'var(--muted-foreground)',
    borderColor: 'var(--border)',
    accentColor: 'var(--primary)',
    oddRowBackgroundColor: 'var(--card)',
    rowHoverColor: 'var(--accent)',
    selectedRowBackgroundColor: 'var(--accent)',
    rowHeight: t.density.compact.row,
    headerHeight: t.density.compact.row,
    spacing: t.space.base,
    cellHorizontalPadding: t.space.base * 3,
    borderRadius: t.radius.sm,
    wrapperBorderRadius: t.radius.md,
    columnBorder: false,
    headerColumnBorder: false,
  };
  return HEADER
    + '// Use with AG Grid\'s Theming API: themeQuartz.withParams(gridParams).\n'
    + '// Colours are CSS variables, so the same theme follows light and dark.\n'
    + `export const gridParams = ${JSON.stringify(params, null, 2)};\n\n`
    + `export const comfortableRow = ${t.density.comfortable.row};\n`;
}

function echartsTheme(c, font) {
  const axis = {
    axisLine: { show: true, lineStyle: { color: c.chart.axis } },
    axisTick: { show: false },
    axisLabel: { color: c.chart.text, fontSize: 12 },
    splitLine: { show: true, lineStyle: { color: c.chart.grid } },
    nameTextStyle: { color: c.chart.text },
  };
  return {
    color: c.site,
    backgroundColor: 'transparent',
    textStyle: { fontFamily: font, color: c.foreground },
    title: { textStyle: { color: c.foreground, fontWeight: 600 }, subtextStyle: { color: c.chart.text } },
    legend: { textStyle: { color: c.chart.text } },
    tooltip: {
      backgroundColor: c.popover, borderColor: c.border,
      textStyle: { color: c['popover-foreground'] },
    },
    categoryAxis: { ...axis, splitLine: { show: false } },
    valueAxis: axis,
    timeAxis: axis,
    line: { symbol: 'none', lineStyle: { width: 2 } },
    bar: { itemStyle: { borderRadius: 2 } },
    visualMap: { textStyle: { color: c.chart.text } },
    markLine: { lineStyle: { color: c.chart.target } },
  };
}

function echartsJs(t) {
  const themes = { light: echartsTheme(t.color.light, t.font.sans), dark: echartsTheme(t.color.dark, t.font.sans) };
  return HEADER
    + '// Register with echarts.registerTheme(\'triagehub-light\', echartsThemes.light) and the same for dark.\n'
    + `export const echartsThemes = ${JSON.stringify(themes, null, 2)};\n`;
}

function tokensJs(t) {
  return HEADER + `export const zones = ${JSON.stringify(t.zone, null, 2)};\n`;
}

export function generate() {
  const t = JSON.parse(readFileSync(new URL('tokens/tokens.json', root), 'utf8'));
  return {
    [`${OUT}/tokens.css`]: tokensCss(t),
    [`${OUT}/tailwind-theme.css`]: tailwindCss(t),
    [`${OUT}/ag-grid-theme.js`]: agGridJs(t),
    [`${OUT}/echarts-theme.js`]: echartsJs(t),
    [`${OUT}/tokens.js`]: tokensJs(t),
  };
}

if (process.argv[1] === fileURLToPath(import.meta.url)) {
  for (const [path, content] of Object.entries(generate())) writeFileSync(new URL(path, root), content);
  console.log('tokens: wrote', Object.keys(generate()).length, 'files');
}
