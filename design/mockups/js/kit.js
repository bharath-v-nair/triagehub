// UI kit page: tokens and components in one place, light or dark, compact or comfortable.
import { devices } from './manifest.js';
import { html, icon, zoneBadge, zoneText, timer, statusChip, alert, kbd } from './ui.js';
import { zones } from '../tokens/tokens.js';
import { grid, cell } from './grid.js';
import { chart, palette } from './charts.js';

const p = new URLSearchParams(location.search);
const theme = p.get('theme') === 'dark' ? 'dark' : 'light';
const device = devices[p.get('device')] ? p.get('device') : 'laptop';
const root = document.documentElement;
root.dataset.theme = theme;
root.classList.toggle('dark', theme === 'dark');
root.dataset.density = devices[device].density;
const ctx = { theme, device };

const css = (n) => getComputedStyle(root).getPropertyValue(`--${n}`).trim();
const swatch = (name, label = name) => html`<li class="flex items-center gap-3"><span class="w-10 h-10 rounded border border-border shrink-0" style="background:var(--${name})"></span>
  <span class="min-w-0"><span class="block font-semibold text-sm">${label}</span><span class="block text-xs text-muted-foreground num">--${name} · ${css(name)}</span></span></li>`;
const section = (id, title, body, note = '') => html`<section class="panel p-5" aria-labelledby="${id}"><h2 id="${id}" class="text-lg">${title}</h2>${note ? html`<p class="text-muted-foreground text-sm mt-1">${note}</p>` : ''}<div class="mt-4">${body}</div></section>`;

function render() {
  const z = Object.keys(zones);
  return html`<a href="#main" class="sr-only focus:not-sr-only btn btn-primary">Skip to content</a>
  <header class="px-6 py-4 bg-card border-b border-border flex items-center gap-4 flex-wrap">
    <h1 class="text-xl">TriageHub UI kit</h1><span class="text-muted-foreground">${theme} theme · ${devices[device].density} density</span>
    <nav class="ml-auto flex gap-2" aria-label="Kit views">
      <a class="btn btn-outline" href="kit.html?theme=${theme === 'dark' ? 'light' : 'dark'}&device=${device}">${theme === 'dark' ? 'Light' : 'Dark'} theme</a>
      <a class="btn btn-outline" href="kit.html?theme=${theme}&device=${device === 'tablet' ? 'laptop' : 'tablet'}">${device === 'tablet' ? 'Compact' : 'Comfortable'} density</a>
      <a class="btn btn-ghost" href="index.html">All screens</a></nav>
  </header>
  <main id="main" class="p-6 space-y-6 max-w-[90rem] mx-auto">
    ${section('k-zones', 'Zones', html`<div class="space-y-4">
      <div class="flex flex-wrap gap-3 items-center">${z.map((k) => zoneBadge(k))}${zoneBadge(null)}${zoneBadge('incomplete')}</div>
      <div class="flex flex-wrap gap-3 items-center">${z.map((k) => zoneBadge(k, { size: 'lg' }))}</div>
      <div class="flex flex-wrap gap-3 items-center">${z.map((k) => zoneBadge(k, { size: 'xl' }))}</div>
      <div class="flex flex-wrap gap-6 items-center">${z.map((k) => zoneText(k, `${zones[k].label} · ${zones[k].meaning}`))}</div>
      <div class="grid grid-cols-4 gap-3">${z.map((k) => html`<div class="tint-${k} rounded p-3">${zoneText(k)}<p class="text-sm mt-1"><span lang="ml">${zones[k].labelMl}</span> · tint for rows and headers</p></div>`)}</div>
      <ul class="grid grid-cols-4 gap-3">${z.map((k) => html`<li class="space-y-2">${swatch(`zone-${k}-fill`, `${zones[k].label} fill`)}${swatch(`zone-${k}-edge`, 'edge (shape ≥ 3:1)')}${swatch(`zone-${k}-fg`, 'text on surface')}</li>`)}</ul>
    </div>`, 'Reserved for zones only. Always colour + icon + word. Fills are the same in both themes.')}
    ${section('k-timers', 'Timers and connection', html`<div class="space-y-4">
      <div class="flex flex-wrap gap-3 items-center">${timer('on-time', 'in 12 min')}${timer('due-soon', 'due in 4 min')}${timer('overdue', 'overdue 12 min')}${timer('critical', 'critical · overdue 31 min')}</div>
      <div class="flex flex-wrap gap-3 items-center">${statusChip('live')}${statusChip('connecting')}${statusChip('offline', '3 min')}${statusChip('polling')}${statusChip('unsynced')}</div>
    </div>`, 'Text is always present. Critical pulses once (off under reduced motion).')}
    ${section('k-alerts', 'Alerts', html`<div class="grid grid-cols-2 gap-3">
      ${alert('info', 'Saved on this tablet', 'Sends when the connection returns.')}
      ${alert('warning', 'Offline: board frozen at 10:39', 'Check the Red area in person.')}
      ${alert('critical', 'Wrong PIN', '3 tries left.')}
      ${alert('critical-solid', 'Not sent for 2 min: token 047, Red', 'Tell the doctor in person.')}
    </div>`, 'Warning and critical use amber and plum, never zone red.')}
    ${section('k-controls', 'Buttons, fields and chips', html`<div class="space-y-5">
      <div class="flex flex-wrap gap-3 items-center"><button class="btn btn-primary">Confirm Red</button><button class="btn btn-secondary">Secondary</button><button class="btn btn-outline">${icon('lock')}Lock / Switch user</button><button class="btn btn-ghost">Ghost</button><button class="btn btn-critical">Critical action</button><button class="btn btn-primary" aria-disabled="true">Disabled</button><button class="btn btn-primary btn-lg">${icon('printer')}Register and print ${kbd('Enter')}</button></div>
      <div class="grid grid-cols-3 gap-4"><div><label class="label" for="k1">Name</label><input class="input" id="k1" placeholder="Type a name"></div>
        <div><label class="label" for="k2">Password</label><input class="input" id="k2" type="password" aria-invalid="true" aria-describedby="k2e" value="xxxxxx"><p class="field-error" id="k2e">${icon('alert')}Password not recognised</p></div>
        <div><p class="label" id="k3">Airway</p><div class="flex gap-2" role="radiogroup" aria-labelledby="k3"><button class="chip" role="radio" aria-checked="true">${icon('check', 'check')}Patent</button><button class="chip" role="radio" aria-checked="false">${icon('check', 'check')}Threatened</button><button class="chip" role="radio" aria-checked="false">${icon('check', 'check')}Obstructed</button></div></div></div>
      <div class="flex gap-4 items-start"><div class="w-72"><p class="label">Keypad</p><div class="keypad" role="group" aria-label="Sample keypad">${['1', '2', '3', '4', '5', '6', '7', '8', '9'].map((k) => html`<button class="key">${k}</button>`)}<button class="key key-action">Clear</button><button class="key">0</button><button class="key key-action" aria-label="Delete last digit">${icon('backspace', 'w-6 h-6 mx-auto')}</button></div></div>
        <div class="flex-1"><p class="label">Vitals</p><div class="grid grid-cols-3 gap-3"><button class="vital"><span class="v-label">SpO2</span><span><span class="v-value">91</span><span class="v-unit">%</span></span></button><button class="vital" aria-expanded="true"><span class="v-label">Resp. rate</span><span><span class="v-value">2</span><span class="v-unit">/min</span></span></button><button class="vital"><span class="v-label">Pulse</span><span class="v-empty">Tap to enter</span></button></div>
        <p class="label mt-4">Loading</p><div class="space-y-2" aria-hidden="true"><div class="skeleton h-5 w-2/3"></div><div class="skeleton h-5"></div></div></div></div>
    </div>`)}
    ${section('k-type', 'Type', html`<div class="space-y-2">
      <p class="text-4xl font-semibold num">047 · 10:42 · 118/min</p><p class="text-2xl font-semibold">Confirm patient before saving</p><p class="text-lg">Body large: dizziness, fall at home</p>
      <p>Body: IBM Plex Sans, tabular figures for tokens and timers. Minimum 16 px on tablets, 14 px dense.</p><p class="text-sm text-muted-foreground">Small: rules v1 provisional · demo only</p>
      <p class="text-xl" lang="ml">ടോക്കൺ · അത്യാഹിത വിഭാഗം · ചുവപ്പ് · മഞ്ഞ · പച്ച</p></div>`, 'IBM Plex Sans and Noto Sans Malayalam, both self-hosted.')}
    ${section('k-neutrals', 'Neutrals and action colour', html`<ul class="grid grid-cols-4 gap-3">${['background', 'card', 'muted', 'secondary', 'border', 'input', 'foreground', 'muted-foreground', 'primary', 'primary-foreground', 'accent', 'ring'].map((n) => swatch(n))}</ul>`, 'Cool greys; one action blue that is not a zone colour. Names match spartan/ui.')}
    ${section('k-site', 'Site palette and charts', html`<ul class="grid grid-cols-7 gap-3 mb-4">${[1, 2, 3, 4, 5, 6, 7].map((i) => swatch(`site-${i}`, `Site ${i}`))}</ul>
      <div class="grid grid-cols-2 gap-4"><div id="kit-chart" class="h-56" role="img" aria-label="Sample bar chart of arrivals by site"></div><div id="kit-grid"></div></div>`, 'Seven colour-blind-separated hues for comparing sites; never used for zones.')}
  </main>`;
}

document.getElementById('app').innerHTML = String(render());
const t = palette(ctx);
chart('kit-chart', ctx, {
  grid: { left: 40, right: 40, top: 8, bottom: 24 },
  xAxis: { type: 'value' }, yAxis: { type: 'category', data: ['TVM', 'S2', 'S3', 'S4', 'S5', 'S6', 'S7'], inverse: true },
  series: [{ type: 'bar', data: [214, 132, 118, 97, 143, 88, 105].map((v, i) => ({ value: v, itemStyle: { color: t.color[i] } })), label: { show: true, position: 'right', color: css('foreground') } }],
});
grid(document.getElementById('kit-grid'), {
  domLayout: 'autoHeight',
  rowData: [{ zone: 'red', token: '036', w: 50 }, { zone: 'yellow', token: '052', w: 13 }, { zone: 'green', token: '034', w: 58 }],
  columnDefs: [{ headerName: 'Zone', field: 'zone', width: 130, cellRenderer: cell((r) => zoneBadge(r.zone)) }, { headerName: 'Token', field: 'token', flex: 1 }, { headerName: 'Waiting', field: 'w', flex: 1, valueFormatter: (q) => `${q.value} min` }],
}, { comfortable: devices[device].density === 'comfortable' });
await document.fonts.ready;
root.dataset.ready = '';
